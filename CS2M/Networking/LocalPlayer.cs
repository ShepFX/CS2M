using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Colossal;
using Colossal.PSI.Common;
using Colossal.PSI.Environment;
using CS2M.API.Commands;
using CS2M.API.Networking;
using CS2M.BaseGame;
using CS2M.Commands;
using CS2M.Commands.ApiServer;
using CS2M.Commands.Data.Internal;
using CS2M.Helpers;
using CS2M.Mods;
using CS2M.UI;
using CS2M.Util;
using LiteNetLib;
using Unity.Entities;

namespace CS2M.Networking
{
    public class LocalPlayer : Player
    {
        // Joiner: the host's city while it arrives, and the number of the newest transfer seen
        private WorldDownload _download;
        private int _transfer;
        private readonly SaveLoadHelper _saveLoadHelper;
        private NetworkManager _networkManager;
        private UISystem _uiSystem;

        // Joiner: gets back into the session after the connection was lost
        private readonly ReconnectPlan _reconnect = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private ConnectionConfig _connectionConfig;

        public LocalPlayer()
        {
            PlayerStatusChangedEvent += PlayerStatusChanged;
            PlayerTypeChangedEvent += PlayerTypeChanged;
            _saveLoadHelper = World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<SaveLoadHelper>();
        }

        public bool GetServerInfo(ConnectionConfig connectionConfig)
        {
            if (PlayerStatus != PlayerStatus.INACTIVE)
            {
                return false;
            }

            _reconnect.Forget();
            // What the last attempt ended with says nothing about this one
            NetworkInterface.DisconnectNotice = null;
            _uiSystem.SetJoinErrors();
            return StartConnecting(connectionConfig);
        }

        private bool StartConnecting(ConnectionConfig connectionConfig)
        {
            // Whatever a previous connection left waiting is already in the city we're about to download
            InboundQueues.ClearAll();
            _download = null;
            _transfer = 0;

            _connectionConfig = connectionConfig;
            _networkManager = new NetworkManager();

            _networkManager.NatHolePunchSuccessfulEvent += NatConnect;
            _networkManager.NatHolePunchFailedEvent += DirectConnect;
            _networkManager.ClientConnectSuccessfulEvent += ConnectionEstablished;
            _networkManager.ClientConnectFailedEvent += ConnectionFailed;
            _networkManager.ClientDisconnectEvent += Disconnected;
            _networkManager.ClientSetupFailedEvent += SetupFailed;

            if (!_networkManager.InitConnect(connectionConfig))
            {
                _uiSystem.SetJoinErrors("CS2M.UI.JoinError.ClientFailed");
                return false;
            }

            if (!_networkManager.SetupNatConnect())
            {
                _uiSystem.SetJoinErrors("CS2M.UI.JoinError.InvalidIP");
                return false;
            }

            PlayerType = PlayerType.CLIENT;
            PlayerStatus = PlayerStatus.GET_SERVER_INFO;
            return true;
        }

        public bool NatConnect()
        {
            if (PlayerStatus != PlayerStatus.GET_SERVER_INFO)
            {
                return false;
            }

            if (!_networkManager.Connect())
            {
                ConnectionFailed();
                return false;
            }

            PlayerStatus = PlayerStatus.NAT_CONNECT;
            return true;
        }

        public bool DirectConnect()
        {
            if (PlayerStatus != PlayerStatus.GET_SERVER_INFO &&
                PlayerStatus != PlayerStatus.NAT_CONNECT)
            {
                return false;
            }

            if (!_networkManager.Connect())
            {
                ConnectionFailed();
                return false;
            }

            PlayerStatus = PlayerStatus.DIRECT_CONNECT;
            return true;
        }

        public bool SetupFailed()
        {
            _uiSystem.SetJoinErrors("CS2M.UI.JoinError.InvalidIP");
            Inactive();
            // Looking up the host's name also fails while this PC is offline
            PlanReconnect();
            return true;
        }

        public bool ConnectionFailed()
        {
            _uiSystem.SetJoinErrors("CS2M.UI.JoinError.FailedToConnect");
            Inactive();
            PlanReconnect();
            return true;
        }

        /// <summary>
        ///     The connection to the host ended.
        /// </summary>
        /// <param name="mayReconnect">
        ///     True when it was lost or the host can't take us right now, false when the host ended it.
        /// </param>
        public bool Disconnected(bool mayReconnect)
        {
            bool reconnecting = Reconnecting;
            // The host turned the connection down (banned, session full): its reason belongs with the join errors
            if (!reconnecting && NetworkInterface.DisconnectNotice != null &&
                (PlayerStatus == PlayerStatus.NAT_CONNECT || PlayerStatus == PlayerStatus.DIRECT_CONNECT))
            {
                _uiSystem.SetJoinErrors("text:" + NetworkInterface.DisconnectNotice);
                NetworkInterface.DisconnectNotice = null;
            }

            Inactive();
            if (mayReconnect)
            {
                PlanReconnect();
            }
            else if (reconnecting)
            {
                GiveUpReconnecting();
            }
            else
            {
                _reconnect.Forget();
            }

            return true;
        }

        /// <summary>
        ///     Whether the connection was lost and the mod is getting back into the session.
        /// </summary>
        public bool Reconnecting => _reconnect.Attempt > 0 && (_reconnect.Waiting ||
            (PlayerStatus != PlayerStatus.INACTIVE && PlayerStatus != PlayerStatus.PLAYING));

        /// <summary>
        ///     The current reconnect attempt, from 1.
        /// </summary>
        public int ReconnectAttempt => _reconnect.Attempt;

        /// <summary>
        ///     Plans the next attempt to get back into the session. Does nothing if the player was never in one,
        ///     so a first join that fails still just shows its error.
        /// </summary>
        private void PlanReconnect()
        {
            if (_reconnect.Session == null)
            {
                return;
            }

            if (!_reconnect.PlanNext(_clock.Elapsed.TotalSeconds))
            {
                GiveUpReconnecting();
                return;
            }

            // Only the last attempt's errors are worth showing
            NetworkInterface.DisconnectNotice = null;
            _uiSystem.SetJoinErrors();
            Log.Info($"Connection to the host lost, reconnect attempt {_reconnect.Attempt} of {ReconnectPlan.MaxAttempts} follows");
        }

        private void GiveUpReconnecting()
        {
            if (_reconnect.Session == null)
            {
                return;
            }

            Log.Info("Could not reconnect to the host");
            _reconnect.Forget();
            // The host's own reason (kicked, banned) comes first
            NetworkInterface.DisconnectNotice ??= "CS2M.UI.Reconnect.Failed".Translate();
        }

        /// <summary>
        ///     The "Cancel" button while reconnecting.
        /// </summary>
        public void CancelReconnect()
        {
            if (Reconnecting)
            {
                Leave();
            }
        }

        /// <summary>
        ///     The player ends the session, or stops trying to get back into it.
        /// </summary>
        public void Leave()
        {
            _reconnect.Forget();
            if (PlayerStatus != PlayerStatus.INACTIVE)
            {
                Inactive();
            }
        }

        /// <summary>
        ///     The game is about to load a city or the main menu. Unless it's the host's city, the player has moved
        ///     on: reconnecting would pull them out of what they're doing, and staying connected would send the other
        ///     city's name, taxes and edits into the session. The same goes for a host, whose joiners would get them.
        /// </summary>
        public void GameLoading()
        {
            if (PlayerStatus != PlayerStatus.LOADING_MAP)
            {
                CancelReconnect();
                _reconnect.Forget();
                if (PlayerStatus != PlayerStatus.INACTIVE)
                {
                    Log.Info("Leaving the session: another city or the main menu is loading");
                    Inactive();
                }
            }
        }

        // This install's key, read when it's first needed
        private PlayerIdentity _identity;

        private PlayerIdentity Identity
        {
            get
            {
                if (_identity == null)
                {
                    string path = Path.Combine(EnvPath.kUserDataPath, "ModsData", Mod.Name, "player.key");
                    _identity = PlayerIdentity.LoadOrCreate(path, out string problem);
                    if (problem != null)
                    {
                        Log.Warn($"This install's player key can't be kept ({problem}), so hosts will see a new player each time");
                    }
                }

                return _identity;
            }
        }

        /// <summary>
        ///     Joiner: the code to compare with the host's while waiting to be let in, or "".
        /// </summary>
        public string JoinCode =>
            PlayerType == PlayerType.CLIENT && PlayerStatus == PlayerStatus.WAITING_TO_JOIN ? _networkManager.Link?.Code ?? "" : "";

        /// <summary>
        ///     Host: shows a joiner that this is the session with the password they typed. Null without a password.
        /// </summary>
        public byte[] HostPasswordProof(SecureLink link)
        {
            byte[] key = _networkManager.PasswordKey;
            return key != null ? PasswordProof.FromHost(key, link.Binding) : null;
        }

        /// <summary>
        ///     Joiner: whether the host knows the password this player typed. If not, someone else may be answering in
        ///     its place, so the join ends before their city is loaded. Always true without a password.
        /// </summary>
        public bool CheckHostPassword(byte[] proof)
        {
            SecureLink link = _networkManager?.Link;
            byte[] key = _networkManager?.PasswordKey;
            if (PlayerType != PlayerType.CLIENT || link == null)
            {
                return false;
            }

            if (key == null || PasswordProof.Matches(PasswordProof.FromHost(key, link.Binding), proof))
            {
                return true;
            }

            Log.Warn("The host doesn't know the password that was typed");
            _uiSystem.SetJoinErrors("CS2M.UI.JoinError.HostPassword");
            Inactive();
            GiveUpReconnecting();
            return false;
        }

        /// <summary>
        ///     Called once the connection is encrypted: asks to join.
        /// </summary>
        public bool ConnectionEstablished()
        {
            if (PlayerStatus != PlayerStatus.NAT_CONNECT &&
                PlayerStatus != PlayerStatus.DIRECT_CONNECT)
            {
                return false;
            }

            SecureLink link = _networkManager.Link;
            byte[] passwordKey = _networkManager.PasswordKey;
            SendToServer(new PreconditionsCheckCommand
            {
                Username = Username,
                PasswordProof = passwordKey != null ? PasswordProof.FromJoiner(passwordKey, link.Binding) : null,
                PlayerKey = Identity.PublicKey,
                PlayerSignature = Identity.Sign(link.Binding),
                ModVersion = VersionUtil.GetModVersion(),
                GameVersion = VersionUtil.GetGameVersion(),
                Mods = ModSupport.Instance.RequiredModsForSync,
                DlcIds = DlcCompat.RequiredDLCsForSync,
            });

            PlayerStatus = PlayerStatus.CONNECTION_ESTABLISHED;
            return true;
        }

        public void PreconditionsError(PreconditionsErrorCommand command)
        {
            // Only an answer to our own join request; never ends a session we're already in
            if (PlayerType != PlayerType.CLIENT || PlayerStatus != PlayerStatus.CONNECTION_ESTABLISHED)
            {
                Log.Warn("Ignored a join error outside of joining");
                return;
            }

            Inactive();

            // Until the host notices that our old connection is gone, it still holds our name and slot
            const PreconditionsUtil.Errors temporary =
                PreconditionsUtil.Errors.USERNAME_NOT_AVAILABLE | PreconditionsUtil.Errors.SERVER_FULL;
            if (_reconnect.Session != null && (command.Errors & ~temporary) == PreconditionsUtil.Errors.NONE)
            {
                PlanReconnect();
                return;
            }

            GiveUpReconnecting();
            command.DlcIds ??= new List<int>();
            command.Mods ??= new List<string>();
            var errors = new List<string>();
            PreconditionsUtil.Errors err = command.Errors;
            if (err.HasFlag(PreconditionsUtil.Errors.GAME_VERSION_MISMATCH))
            {
                errors.Add("precondition:GAME_VERSION_MISMATCH");
                errors.Add(command.GameVersion.ToString());
                errors.Add(VersionUtil.GetGameVersion().ToString());
            }

            if (err.HasFlag(PreconditionsUtil.Errors.MOD_VERSION_MISMATCH))
            {
                errors.Add("precondition:MOD_VERSION_MISMATCH");
                errors.Add(command.ModVersion.ToString());
                errors.Add(VersionUtil.GetModVersion().ToString());
            }

            if (err.HasFlag(PreconditionsUtil.Errors.USERNAME_NOT_AVAILABLE))
            {
                errors.Add("precondition:USERNAME_NOT_AVAILABLE");
            }

            if (err.HasFlag(PreconditionsUtil.Errors.SERVER_FULL))
            {
                errors.Add("precondition:SERVER_FULL");
            }

            if (err.HasFlag(PreconditionsUtil.Errors.PASSWORD_INCORRECT))
            {
                errors.Add("precondition:PASSWORD_INCORRECT");
            }

            if (err.HasFlag(PreconditionsUtil.Errors.DLCS_MISMATCH))
            {
                List<int> clientDLCs = DlcCompat.RequiredDLCsForSync;
                List<int> serverDLCs = command.DlcIds;

                IEnumerable<string> serverNotClient = serverDLCs.Where(mod => !clientDLCs.Contains(mod))
                    .Select(id => DlcCompat.GetDisplayName(new DlcId(id)));

                errors.Add("precondition:DLCS_MISMATCH");
                errors.Add(string.Join(", ", serverNotClient));
                // DLCs only we have don't keep us out
                errors.Add("");
            }

            if (err.HasFlag(PreconditionsUtil.Errors.MODS_MISMATCH))
            {
                List<string> clientMods = ModSupport.Instance.RequiredModsForSync;
                List<string> serverMods = command.Mods;

                IEnumerable<string> clientNotServer = clientMods.Where(mod => !serverMods.Contains(mod));
                IEnumerable<string> serverNotClient = serverMods.Where(mod => !clientMods.Contains(mod));

                errors.Add("precondition:MODS_MISMATCH");
                errors.Add(string.Join(", ", serverNotClient));
                errors.Add(string.Join(", ", clientNotServer));
            }

            _uiSystem.SetJoinErrors(errors.ToArray());
        }

        /// <summary>
        ///     The host is asked whether to let us in.
        /// </summary>
        public void WaitingForHost()
        {
            if (PlayerType == PlayerType.CLIENT && PlayerStatus == PlayerStatus.CONNECTION_ESTABLISHED)
            {
                PlayerStatus = PlayerStatus.WAITING_TO_JOIN;
            }
        }

        /// <summary>
        ///     The "Cancel" button while waiting for that.
        /// </summary>
        public void CancelJoin()
        {
            if (PlayerType == PlayerType.CLIENT && PlayerStatus == PlayerStatus.WAITING_TO_JOIN)
            {
                Leave();
            }
        }

        /// <summary>
        ///     The host let us in.
        /// </summary>
        public bool WaitingToJoin()
        {
            WaitingForHost();
            return DownloadingMap();
        }

        public bool DownloadingMap()
        {
            if (PlayerStatus != PlayerStatus.WAITING_TO_JOIN)
            {
                return false;
            }

            // Change state to downloading map, next step is to wait until all
            // map packets have been received by `SliceReceived` below.
            PlayerStatus = PlayerStatus.DOWNLOADING_MAP;
            _uiSystem.SetLoadProgress(0, 0);
            FinishDownload();
            return true;
        }

        public void SliceReceived(WorldTransferCommand cmd)
        {
            // What's left of a transfer that a newer one replaced
            if (PlayerType != PlayerType.CLIENT || cmd.Transfer < _transfer)
            {
                return;
            }

            if (cmd.Transfer > _transfer && !StartDownload(cmd))
            {
                return;
            }

            // Null when this transfer was turned down
            if (_download == null)
            {
                return;
            }

            if (cmd.TotalBytes != _download.TotalBytes || !_download.Add(cmd.Offset, cmd.WorldSlice))
            {
                Log.Warn("Received a world slice that doesn't fit the transfer");
                _download = null;
                DownloadFailed();
                return;
            }

            _uiSystem.SetLoadProgress(_download.ReceivedBytes, _download.TotalBytes - _download.ReceivedBytes);
            FinishDownload();
        }

        /// <summary>
        ///     The first slice to arrive of a city the host sends.
        /// </summary>
        private bool StartDownload(WorldTransferCommand cmd)
        {
            _transfer = cmd.Transfer;
            _download = null;

            // Resync: the host sends the city again while we're playing. Going back to downloading sets the
            // multiplayer role to None, so the sync systems hold what arrives until the reloaded city is running.
            if (PlayerStatus == PlayerStatus.PLAYING)
            {
                Log.Info("Resync: the host is sending its city again");
                PlayerStatus = PlayerStatus.DOWNLOADING_MAP;
                _uiSystem.SetLoadProgress(0, 0);
            }

            // The answer to our join request travels on another channel, so slices can overtake it
            if (PlayerStatus != PlayerStatus.DOWNLOADING_MAP && PlayerStatus != PlayerStatus.CONNECTION_ESTABLISHED &&
                PlayerStatus != PlayerStatus.WAITING_TO_JOIN)
            {
                Log.Warn("Received a city, but not in downloading state");
                return false;
            }

            if (cmd.TotalBytes <= 0 || cmd.TotalBytes > WorldDownload.MaxBytes)
            {
                Log.Warn($"The host's city is {cmd.TotalBytes} bytes, more than the {WorldDownload.MaxBytes} allowed");
                DownloadFailed();
                return false;
            }

            _download = new WorldDownload(cmd.TotalBytes);
            return true;
        }

        private void FinishDownload()
        {
            if (_download != null && _download.Complete)
            {
                LoadingMap();
            }
        }

        private void DownloadFailed()
        {
            _uiSystem.SetJoinErrors("CS2M.UI.JoinError.DownloadFailed");
            Inactive();
            GiveUpReconnecting();
        }

        public void LoadingMap()
        {
            if (PlayerStatus != PlayerStatus.DOWNLOADING_MAP)
            {
                return;
            }

            WorldDownload city = _download;
            _download = null;
            PlayerStatus = PlayerStatus.LOADING_MAP;
            TaskManager.instance.EnqueueTask("LoadMap", async () =>
            {
                bool success = false;
                try
                {
                    success = await _saveLoadHelper.LoadGame(city);
                }
                catch (Exception e)
                {
                    Log.Error("Loading the host's city failed", e);
                }

                city = null; // Clean up save game memory
                if (success)
                {
                    Playing();
                }
                else if (PlayerStatus == PlayerStatus.LOADING_MAP)
                {
                    // The join menu is closed by now, so the notice says it too
                    _uiSystem.SetJoinErrors("CS2M.UI.JoinError.LoadFailed");
                    NetworkInterface.DisconnectNotice = "CS2M.UI.JoinError.LoadFailed";
                    Inactive();
                }
            });
        }

        public bool Playing()
        {
            if (PlayerStatus != PlayerStatus.LOADING_MAP)
            {
                return false;
            }

            PlayerStatus = PlayerStatus.PLAYING;
            return true;
        }

        // INACTIVE -> PLAYING (Server)
        public bool Playing(ConnectionConfig connectionConfig)
        {
            if (PlayerStatus != PlayerStatus.INACTIVE)
            {
                return false;
            }

            _reconnect.Forget();
            _networkManager = new NetworkManager();

            bool serverStarted = _networkManager.StartServer(connectionConfig);
            if (!serverStarted)
            {
                return false;
            }

            //TODO: Setup server variables (player list, etc.)

            PlayerStatus = PlayerStatus.PLAYING;
            PlayerType = PlayerType.SERVER;

            return true;
        }

        public void Blocked()
        {
        }

        // PLAYING -> INACTIVE
        public bool Inactive()
        {
            // if (PlayerStatus != PlayerStatus.PLAYING)
            // {
            //     return false;
            // }

            if (PlayerType == PlayerType.SERVER)
            {
                //TODO: Clear the remaining server variables
                NetworkInterface.Instance.ClearRemotePlayers();
            }
            else if (PlayerType == PlayerType.CLIENT)
            {
                //TODO: Clean-Up client
            }

            _networkManager?.Stop();
            HostContent.Clear();
            Permissions.Allowed = Permission.All;

            PlayerStatus = PlayerStatus.INACTIVE;
            PlayerType = PlayerType.NONE;
            return true;
        }

        public void OnUpdate()
        {
            if (_uiSystem == null)
            {
                _uiSystem = World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<UISystem>();
            }

            if (PlayerStatus != PlayerStatus.INACTIVE)
            {
                _networkManager.ProcessEvents();
            }
            // The connection can drop while the host's city is still loading; let that finish first
            else if (!SaveLoadHelper.IsLoading && _reconnect.TakeDue(_clock.Elapsed.TotalSeconds))
            {
                Log.Info($"Reconnecting to the host (attempt {_reconnect.Attempt} of {ReconnectPlan.MaxAttempts})");
                if (!StartConnecting(_reconnect.Session))
                {
                    PlanReconnect();
                }
            }
        }

        public void UpdateUsername(string username)
        {
            if (PlayerStatus != PlayerStatus.INACTIVE)
            {
                //TODO: Print Warning
                return;
            }

            Username = username;
        }

        public void UpdatePlayerType(PlayerType playerType)
        {
            PlayerType = playerType;
        }

        public void SendToAll(CommandBase message)
        {
            message.SenderId = PlayerId;
            if (PlayerType == PlayerType.SERVER)
            {
                _networkManager.SendToAllClients(message);
            }
            else
            {
                _networkManager.SendToServer(message);
            }
        }

        public void SendToClient(NetPeer peer, CommandBase message)
        {
            message.SenderId = PlayerId;
            _networkManager.SendToClient(peer, message);
        }

        public void SendToServer(CommandBase message)
        {
            if (PlayerType == PlayerType.CLIENT)
            {
                message.SenderId = PlayerId;
                _networkManager.SendToServer(message);
            }
        }

        public void SendToClients(CommandBase message)
        {
            if (PlayerType == PlayerType.SERVER)
            {
                message.SenderId = PlayerId;
                _networkManager.SendToAllClients(message);
            }
        }

        public void SendToApiServer(ApiCommandBase message)
        {
            _networkManager.SendToApiServer(message);
        }

        public void PlayerStatusChanged(PlayerStatus oldPlayerStatus, PlayerStatus newPlayerStatus)
        {
            Log.Debug($"LocalPlayer: changed player status from {oldPlayerStatus} to {newPlayerStatus}");
            UpdateRole(newPlayerStatus, PlayerType);
            if (PlayerType == PlayerType.CLIENT && newPlayerStatus == PlayerStatus.LOADING_MAP)
            {
                _reconnect.Joined(_connectionConfig);
            }
            else if (PlayerType == PlayerType.CLIENT && newPlayerStatus == PlayerStatus.PLAYING)
            {
                _reconnect.Playing(_clock.Elapsed.TotalSeconds);
            }
        }

        public void PlayerTypeChanged(PlayerType oldPlayerType, PlayerType newPlayerType)
        {
            Log.Debug($"LocalPlayer: changed player type from {oldPlayerType} to {newPlayerType}");
            UpdateRole(PlayerStatus, newPlayerType);
        }

        /// <summary>
        ///     The BaseGame sync systems only send and apply while this isn't None. A client only gets a role
        ///     once it's playing: before that there's no connection to send on, and the city isn't loaded.
        ///     Takes the new values from the change events, which fire before the property is updated.
        /// </summary>
        private static void UpdateRole(PlayerStatus status, PlayerType type)
        {
            Command.CurrentRole = status != PlayerStatus.PLAYING ? MultiplayerRole.None : type switch
            {
                PlayerType.SERVER => MultiplayerRole.Server,
                PlayerType.CLIENT => MultiplayerRole.Client,
                _ => MultiplayerRole.None
            };
            Log.Info($"Multiplayer role: {Command.CurrentRole}");
        }
    }
}
