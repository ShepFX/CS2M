using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Colossal;
using CS2M.API;
using CS2M.API.Commands;
using CS2M.API.Networking;
using CS2M.BaseGame;
using CS2M.Commands;
using CS2M.Commands.ApiServer;
using CS2M.Commands.Data.Internal;
using CS2M.Helpers;
using CS2M.Util;
using LiteNetLib;
using Unity.Entities;

namespace CS2M.Networking
{
    public class NetworkInterface
    {
        public delegate void OnPlayerConnected(Player player);

        public delegate void OnPlayerDisconnected(Player player);

        public delegate void OnPlayerJoined(Player player);

        public delegate void OnPlayerLeft(Player player);

        private static NetworkInterface _instance;

        public readonly LocalPlayer LocalPlayer = new();

        /// <summary>
        ///     List of all players, which are connected on network level
        /// </summary>
        public List<Player> PlayerListConnected = new();

        /// <summary>
        ///     List of all players, which are connected on game level
        /// </summary>
        public List<Player> PlayerListJoined = new();

        public NetworkInterface()
        {
            PlayerListConnected.Add(LocalPlayer);
            PlayerListJoined.Add(LocalPlayer);
        }

        public static NetworkInterface Instance => _instance ??= new NetworkInterface();

        /// <summary>
        ///     The id the host stamps on its own messages. Joiners get 1, 2, 3... in join order.
        /// </summary>
        public const int HostPlayerId = 0;

        // Host: ids are never reused within a run, unlike LiteNetLib's peer ids, so a newcomer can't inherit
        // a player who left (their kick target, cursor or HUD entry)
        private int _nextPlayerId = HostPlayerId + 1;

        /// <summary>
        ///     Why the host disconnected us (kicked/banned), or that hosting started without a backup of the city.
        ///     Shown once in the HUD; null when there's nothing to show.
        /// </summary>
        public static string DisconnectNotice;

        /// <summary>
        ///     Host: what each player may do.
        /// </summary>
        public readonly PlayerPermissions Permissions = new();

        /// <summary>
        ///     Host: tells a player what they may do.
        /// </summary>
        /// <remarks>An overload, because ILRepack can't resolve a default value of an enum from CS2M.BaseGame.</remarks>
        public void SendPermissions(RemotePlayer player)
        {
            SendPermissions(player, Permission.None);
        }

        /// <summary>
        ///     Host: tells a player what they may do, and what a refused change needed.
        /// </summary>
        public void SendPermissions(RemotePlayer player, Permission refused)
        {
            SendToClient(player, new PermissionsCommand
            {
                Allowed = (int)Permissions.Get(player.Identity), Refused = (int)refused
            });
        }

        /// <summary>
        ///     Host: allows or forbids a player something, from now on.
        /// </summary>
        public void SetPermission(int playerId, Permission permission, bool allowed)
        {
            RemotePlayer player = LocalPlayer.PlayerType == PlayerType.SERVER ? GetPlayerById(playerId) : null;
            if (player == null)
            {
                return;
            }

            Permission before = Permissions.Get(player.Identity);
            Permissions.Set(player.Identity, allowed ? before | permission : before & ~permission);
            SendPermissions(player);
            Log.Info($"Player {playerId} may {(allowed ? "now" : "no longer")}: {permission}");
        }

        private BanList _bans;

        /// <summary>
        ///     Host: who may not join, as saved in its mod settings.
        /// </summary>
        public BanList Bans
        {
            get
            {
                if (_bans == null)
                {
                    if (Mod.Instance?.Settings == null)
                    {
                        return new BanList();
                    }

                    _bans = new BanList();
                    _bans.Load(Mod.Instance.Settings.BannedAddresses);
                }

                return _bans;
            }
        }

        /// <summary>
        ///     Host only: disconnects a player (by the id the host stamps on their messages), optionally banning
        ///     them so they can't rejoin. Returns the player's name, or null if not found.
        /// </summary>
        public string Kick(int playerId, bool ban)
        {
            if (LocalPlayer.PlayerType != PlayerType.SERVER)
            {
                return null;
            }

            RemotePlayer player = PlayerListConnected.OfType<RemotePlayer>()
                .FirstOrDefault(p => p.NetPeer != null && p.PlayerId == playerId);
            if (player == null)
            {
                return null;
            }

            // They need the host's yes to come back
            _letIn.Remove(player.Identity);
            if (ban)
            {
                Ban(player.Identity, player.NetPeer);
            }

            NetworkManager.Disconnect(player.NetPeer, ban ? "You were banned by the host" : "You were kicked by the host");
            Log.Info($"{(ban ? "Banned" : "Kicked")} {player.Username}");
            return player.Username;
        }

        private void Ban(string identity, NetPeer peer)
        {
            Bans.Add(identity, peer.Address.ToString());
            SaveBans();
        }

        public int BanCount => Bans.Count;

        public void ClearBans()
        {
            Bans.Clear();
            SaveBans();
        }

        private void SaveBans()
        {
            if (Mod.Instance?.Settings == null)
            {
                return;
            }

            Mod.Instance.Settings.BannedAddresses = Bans.Save();
            Mod.Instance.Settings.ApplyAndSave();
        }

        // Host: players waiting to be let in, oldest first. More than this at once isn't a group of friends.
        private const int MaxJoinRequests = 8;
        private readonly List<JoinRequest> _joinRequests = new();
        private int _nextJoinRequest = 1;

        // Host: installs that were let in since the game started, so a lost connection doesn't need another yes
        private readonly HashSet<string> _letIn = new();

        public IReadOnlyList<JoinRequest> JoinRequests => _joinRequests;

        public bool WasLetIn(string identity) => _letIn.Contains(identity);

        /// <summary>
        ///     Host: how often each player may join. Kept when the server restarts.
        /// </summary>
        public readonly JoinLimiter JoinLimiter = new();

        /// <summary>
        ///     Host: a connection passed the join check. Lets them in, or asks the host first when that is on and
        ///     they weren't let in before.
        /// </summary>
        public void PlayerWantsToJoin(NetPeer peer, PeerState state, string username, string identity)
        {
            state.Identity = identity;
            if (!(Mod.Instance?.Settings?.ApproveJoiners ?? true) || WasLetIn(identity))
            {
                LetIn(peer, state, username);
                return;
            }

            // An earlier try of theirs that is still open
            foreach (JoinRequest old in _joinRequests.Where(r => r.State.Identity == identity).ToList())
            {
                CloseRequest(old, NetworkManager.HostBusy);
            }

            if (_joinRequests.Count >= MaxJoinRequests)
            {
                NetworkManager.Disconnect(peer, NetworkManager.HostBusy);
                return;
            }

            state.Request = new JoinRequest(_nextJoinRequest++, peer, state, username);
            _joinRequests.Add(state.Request);
            Log.Info($"'{username}' waits to be let in");
            Chat.Instance?.PrintGameMessage("CS2M.UI.JoinRequest.Chat".Translate(username));
            LocalPlayer.SendToClient(peer, new JoinWaitingCommand());
        }

        /// <summary>
        ///     Host: answers a player who waits to be let in.
        /// </summary>
        public void AnswerJoinRequest(int requestId, JoinAnswer answer)
        {
            JoinRequest request = _joinRequests.FirstOrDefault(r => r.Id == requestId);
            if (request == null || LocalPlayer.PlayerType != PlayerType.SERVER)
            {
                return;
            }

            if (answer != JoinAnswer.Allow)
            {
                JoinLimiter.Refuse(request.State.Identity, request.State.Address);
                if (answer == JoinAnswer.Ban)
                {
                    Ban(request.State.Identity, request.Peer);
                }

                CloseRequest(request, answer == JoinAnswer.Ban ? NetworkManager.Banned : NetworkManager.Refused);
                return;
            }

            _letIn.Add(request.State.Identity);
            ForgetJoinRequest(request.State);
            // Someone else may have taken the name or the last place meanwhile
            int maxPlayers = ApiServer.GetMaxPlayers();
            if (maxPlayers > 0 && ConnectedPlayerCount >= maxPlayers)
            {
                NetworkManager.Disconnect(request.Peer, NetworkManager.SessionFull);
            }
            else if (IsUsernameTaken(request.Username))
            {
                NetworkManager.Disconnect(request.Peer, "Your username is already in use");
            }
            else
            {
                LetIn(request.Peer, request.State, request.Username);
            }
        }

        /// <summary>
        ///     Host: a waiting player is gone, or no longer waits.
        /// </summary>
        public void ForgetJoinRequest(PeerState state)
        {
            if (state?.Request != null)
            {
                _joinRequests.Remove(state.Request);
                state.Request = null;
            }
        }

        private void CloseRequest(JoinRequest request, string reason)
        {
            ForgetJoinRequest(request.State);
            NetworkManager.Disconnect(request.Peer, reason);
        }

        private void LetIn(NetPeer peer, PeerState state, string username)
        {
            LocalPlayer.SendToClient(peer, new PreconditionsSuccessCommand
            {
                Content = HostContent.Collect(), PasswordProof = LocalPlayer.HostPasswordProof(state.Link)
            });

            // Add the new player as a connected player (sends the city)
            RegisterPlayer(peer, state, username);
        }

        // Joiner: seconds between two resync requests
        private const double ResyncCooldown = 15;

        // Host: each joiner resync costs a full save, so they're limited per player and overall
        private const double HostResyncPerPlayerSeconds = 30;
        private const double HostResyncGlobalSeconds = 10;
        private readonly Stopwatch _lastHostResync = new();

        // Players waiting for the city; see SendWorld
        private readonly List<RemotePlayer> _worldQueue = new();
        // Players the current save is being sent to
        private readonly HashSet<RemotePlayer> _sendingTo = new();
        private bool _sendingWorld;

        // Host: every save freezes its game for a moment. After a few in a row, players who join wait for the next one
        // and get the same city. What the host asks for itself doesn't wait.
        private readonly TokenBucket _saves = new(4, 1 / 30.0);
        private bool _saveNow;

        // Cities on their way to a player, topped up every frame
        private readonly Dictionary<RemotePlayer, WorldUpload> _uploads = new();
        private int _lastTransfer;
        private readonly Stopwatch _lastResyncRequest = new();

        /// <summary>
        ///     Event is triggered, when a player is connected on the network level
        /// </summary>
        public event OnPlayerConnected PlayerConnectedEvent;

        /// <summary>
        ///     Event is triggered, when a player disconnects on the network level
        /// </summary>
        public event OnPlayerDisconnected PlayerDisconnectedEvent;

        /// <summary>
        ///     Event is triggered, when a player joins on the game level
        /// </summary>
        public event OnPlayerJoined PlayerJoinedEvent;

        /// <summary>
        ///     Event is triggered, when a player leaves on the game level
        /// </summary>
        public event OnPlayerLeft PlayerLeftEvent;

        public void OnUpdate()
        {
            LocalPlayer.OnUpdate();
            StartSendingWorld();
            PumpUploads();
        }

        private void PumpUploads()
        {
            if (_uploads.Count == 0)
            {
                return;
            }

            // Players downloading at the same time share the host's upload
            int lanes = Math.Max(1, WorldUpload.MaxLanes / _uploads.Count);
            foreach (KeyValuePair<RemotePlayer, WorldUpload> upload in _uploads.ToList())
            {
                if (!IsConnected(upload.Key) || upload.Value.Pump(lanes))
                {
                    _uploads.Remove(upload.Key);
                }
            }
        }

        public void Connect(ConnectionConfig connectionConfig)
        {
            LocalPlayer.GetServerInfo(connectionConfig);
        }

        public void UpdateLocalPlayerUsername(string username)
        {
            LocalPlayer.UpdateUsername(username);
        }

        public void StartServer(ConnectionConfig connectionConfig)
        {
            LocalPlayer.Playing(connectionConfig);
        }

        public void StopServer()
        {
            LocalPlayer.Leave();
        }

        public void SendToAll(CommandBase message)
        {
            LocalPlayer.SendToAll(message);
        }

        public void SendToClient(Player player, CommandBase message)
        {
            if (player is RemotePlayer remotePlayer)
            {
                LocalPlayer.SendToClient(remotePlayer.NetPeer, message);
            }
            else
            {
                Log.Warn("Trying to send packet to non-csm player, ignoring.");
            }
        }

        public void SendToServer(CommandBase message)
        {
            LocalPlayer.SendToServer(message);
        }

        public void SendToApiServer(ApiCommandBase message)
        {
            LocalPlayer.SendToApiServer(message);
        }

        public void SendToClients(CommandBase message)
        {
            LocalPlayer.SendToClients(message);
        }

        // Players are found through the connection object itself, never by NetPeer.Id: LiteNetLib reuses ids
        public RemotePlayer GetPlayerByPeer(NetPeer peer)
        {
            return (peer?.Tag as PeerState)?.Player;
        }

        public bool IsPeerConnected(NetPeer peer)
        {
            return GetPlayerByPeer(peer) != null;
        }

        public bool IsPeerJoined(NetPeer peer)
        {
            RemotePlayer player = GetPlayerByPeer(peer);
            return player != null && PlayerListJoined.Contains(player);
        }

        public RemotePlayer GetPlayerById(int playerId)
        {
            return PlayerListConnected.OfType<RemotePlayer>().FirstOrDefault(p => p.PlayerId == playerId);
        }

        /// <summary>
        ///     Remote players whose connection is still up.
        /// </summary>
        public IEnumerable<RemotePlayer> ConnectedRemotePlayers =>
            PlayerListConnected.OfType<RemotePlayer>().Where(IsConnected);

        /// <summary>
        ///     Players in the session, the local player included.
        /// </summary>
        public int ConnectedPlayerCount => 1 + ConnectedRemotePlayers.Count();

        /// <summary>
        ///     Host: a player's connection closed. Frees their slot and username.
        /// </summary>
        public void PlayerDisconnected(RemotePlayer player)
        {
            if (player == null)
            {
                return;
            }

            Log.Debug($"RemotePlayer '{player.Username}' ({player.PlayerId}) disconnected.");
            PlayerListConnected.Remove(player);
            PlayerListJoined.Remove(player);
            _worldQueue.Remove(player);
            _uploads.Remove(player);
            PlayerDisconnectedEvent?.Invoke(player);
        }

        /// <summary>
        ///     Forgets every remote player, when the session ends.
        /// </summary>
        public void ClearRemotePlayers()
        {
            PlayerListConnected.RemoveAll(p => p is RemotePlayer);
            PlayerListJoined.RemoveAll(p => p is RemotePlayer);
            _joinRequests.Clear();
            _worldQueue.Clear();
            _saveNow = false;
            _uploads.Clear();
        }

        /// <summary>
        ///     Host: a player was let in. Gives them the next player id and sends them the city, once.
        /// </summary>
        public RemotePlayer RegisterPlayer(NetPeer peer, PeerState state, string username)
        {
            if (state.Player != null)
            {
                return state.Player;
            }

            var player = new RemotePlayer(peer, username, state.Identity, PlayerType.CLIENT) { PlayerId = _nextPlayerId++ };
            state.Player = player;
            Log.Debug($"RemotePlayer '{player.Username}' ({player.PlayerId}) connected.");
            PlayerListConnected.Add(player);
            PlayerConnectedEvent?.Invoke(player);
            SendPermissions(player);

            SendWorld(new List<RemotePlayer> { player });
            return player;
        }

        /// <summary>
        ///     Whether a name is taken by anyone in the session (the host included), ignoring case.
        /// </summary>
        public bool IsUsernameTaken(string username)
        {
            return PlayerListConnected.Any(p => TextRules.SameName(p.Username, username));
        }

        /// <summary>
        ///     The "Resync" button. The host sends its current city to every connected player again; a joiner
        ///     asks the host for it. Either way the joiner reloads the city through the normal join transfer.
        /// </summary>
        public void Resync()
        {
            if (LocalPlayer.PlayerStatus != PlayerStatus.PLAYING)
            {
                return;
            }

            if (LocalPlayer.PlayerType == PlayerType.SERVER)
            {
                List<RemotePlayer> players = PlayerListConnected.OfType<RemotePlayer>().Where(IsConnected).ToList();
                if (players.Count == 0)
                {
                    Chat.Instance?.PrintGameMessage("Resync: nobody else is connected.");
                    return;
                }

                Log.Info($"Resync: sending the city to {players.Count} player(s) again");
                Chat.Instance?.PrintGameMessage("Resync: sending the city to everyone again.");
                _saveNow = true;
                SendWorld(players);
            }
            else if (LocalPlayer.PlayerType == PlayerType.CLIENT)
            {
                // The host saves the whole city for every request; don't let a double click do it twice
                if (_lastResyncRequest.IsRunning && _lastResyncRequest.Elapsed.TotalSeconds < ResyncCooldown)
                {
                    return;
                }

                _lastResyncRequest.Restart();
                Log.Info("Resync: asking the host for its city");
                Chat.Instance?.PrintGameMessage("Resync: asked the host for a fresh copy of the city.");
                // The host resends to whoever's connection the request came on; the name is only informative
                SendToServer(new ResyncRequestCommand { Username = LocalPlayer.Username });
            }
        }

        /// <summary>
        ///     Host: a joiner asked for the city again. Only ever resends to the player who asked (the id the
        ///     host stamped on the request), at most once per <see cref="HostResyncPerPlayerSeconds" /> per player
        ///     and once per <see cref="HostResyncGlobalSeconds" /> overall.
        /// </summary>
        public void ResendWorld(int playerId)
        {
            RemotePlayer player = GetPlayerById(playerId);
            if (player == null || !IsConnected(player) || !(player.NetPeer.Tag is PeerState state))
            {
                RateLimitedLog.Warn("resync-unknown", $"Resync requested by player {playerId}, who isn't connected");
                return;
            }

            if (_worldQueue.Contains(player) || _sendingTo.Contains(player) || _uploads.ContainsKey(player))
            {
                return;
            }

            if ((state.LastResync.IsRunning && state.LastResync.Elapsed.TotalSeconds < HostResyncPerPlayerSeconds) ||
                (_lastHostResync.IsRunning && _lastHostResync.Elapsed.TotalSeconds < HostResyncGlobalSeconds))
            {
                RateLimitedLog.Warn($"resync:{playerId}", $"Resync request from {player.Username} ignored: too soon");
                return;
            }

            state.LastResync.Restart();
            _lastHostResync.Restart();
            Log.Info($"Resync: '{player.Username}' asked for the city again");
            Chat.Instance?.PrintGameMessage($"Resync: sending the city to {player.Username} again.");
            SendWorld(new List<RemotePlayer> { player });
        }

        private static bool IsConnected(RemotePlayer player) =>
            player.NetPeer != null && player.NetPeer.ConnectionState == ConnectionState.Connected;

        /// <summary>
        ///     Saves the city once and sends it to the given players. Requests that arrive while a save is
        ///     running, or too soon after the last few, wait and are sent together afterwards, so two saves never
        ///     overlap and don't follow each other without end.
        /// </summary>
        private void SendWorld(List<RemotePlayer> players)
        {
            foreach (RemotePlayer player in players)
            {
                if (!_worldQueue.Contains(player))
                {
                    _worldQueue.Add(player);
                }
            }

            StartSendingWorld();
        }

        private void StartSendingWorld()
        {
            if (_sendingWorld || _worldQueue.Count == 0 || (!_saves.TryTake() && !_saveNow))
            {
                return;
            }

            _saveNow = false;
            _sendingWorld = true;
            TaskManager.instance.EnqueueTask("LoadMap", async () =>
            {
                try
                {
                    // Players who join from here on get the next save
                    List<RemotePlayer> batch = _worldQueue.Where(IsConnected).ToList();
                    _worldQueue.Clear();
                    _sendingTo.Clear();
                    _sendingTo.UnionWith(batch);
                    if (batch.Count == 0)
                    {
                        return;
                    }

                    // Get max packet size from MTU discovery (the smallest, as every player gets the same slices)
                    int maxPacketSize = batch.Min(p => p.NetPeer.GetMaxSinglePacketSize(DeliveryMethod.ReliableOrdered));
                    maxPacketSize -= 35; // Maximum packet overhead as computed and tested in `PacketSizeOverhead` unit test
                    maxPacketSize -= SecureLink.Overhead;

                    SaveLoadHelper saveLoadHelper =
                        World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<SaveLoadHelper>();
                    SlicedPacketStream stream = await saveLoadHelper.SaveGame(maxPacketSize);

                    int transfer = ++_lastTransfer;
                    Log.Debug($"Sending world with size of {stream.Length} bytes to {batch.Count} player(s). Slice size: {maxPacketSize}");
                    foreach (RemotePlayer player in batch)
                    {
                        // Replaces an older city that is still being sent
                        if (IsConnected(player) && player.NetPeer.Tag is PeerState { Link: { } link })
                        {
                            _uploads[player] = new WorldUpload(player.NetPeer, stream.GetSlices(), (int)stream.Length, transfer,
                                (slice, lane) => link.Seal(CommandInternal.Instance.Serialize(slice),
                                    NetworkManager.StreamOf(DeliveryMethod.ReliableUnordered, lane)));
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Error("Sending the world failed", e);
                }
                finally
                {
                    _sendingWorld = false;
                    _sendingTo.Clear();
                }
            });
        }
    }
}
