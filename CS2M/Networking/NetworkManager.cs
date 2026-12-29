using CS2M.API;
using CS2M.API.Commands;
using CS2M.API.Networking;
using CS2M.BaseGame;
using CS2M.Commands;
using CS2M.Commands.ApiServer;
using CS2M.Mods;
using CS2M.Util;
using LiteNetLib;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using CS2M.Commands.Data.Internal;
using CS2M.Commands.Handler.Internal;
using LiteNetLib.Utils;

namespace CS2M.Networking
{
    /// <summary>
    ///     The LiteNetLib side. Everything here runs on the main thread (events are delivered by PollEvents in
    ///     <see cref="ProcessEvents" />), so no locking is needed.
    /// </summary>
    public class NetworkManager
    {
        private const string ConnectionKey = "CSM";

        // Client: how long NAT punching and connecting may take
        private const double NatTimeoutSeconds = 5;
        private const double ConnectTimeoutSeconds = 5;

        // Client: how long setting up the encryption may take once connected. Longer than the host waits
        // (RegisterTimeoutSeconds, 5 in versions without encryption), so its reason arrives first.
        private const double LinkTimeoutSeconds = 15;

        // Host: a connection that hasn't passed the PreconditionsCheck by then is closed
        private const double RegisterTimeoutSeconds = 10;

        // Host: how long a player waits to be let in
        private const double ApprovalTimeoutSeconds = 3 * 60;

        // Host: hard limits on connections, whatever HostMaxPlayers says
        private const int MaxPeers = 64;
        private const int MaxPendingPeers = 16;
        private const int MaxPendingPerAddress = 2;

        // Host: a peer that goes over its message rate this often is disconnected
        private const int MaxRateDrops = 1000;

        // Largest unconnected (API server) packet we read
        private const int MaxUnconnectedBytes = 8 * 1024;

        // Refusals that pass by themselves: a joiner that lost its connection tries again after these
        public const string SessionFull = "The session is full";
        public const string HostBusy = "The host is busy, try again in a moment";
        public const string JoinedTooOften = "You joined several times in a short while. Try again in a minute.";
        private const string JoinTimedOut = "Joining took too long";
        private const string MessageChanged = "A message was changed on its way to the host";

        // Refusals that don't
        public const string Banned = "You are banned from this session";
        public const string Refused = "The host didn't let you in";

        /// <summary>
        ///     Failed join attempts per address, kept between sessions so restarting the server doesn't reset them.
        /// </summary>
        private static readonly JoinGuard JoinGuard = new JoinGuard();

        private readonly NetManager _netManager;
        private readonly ApiServer _apiServer;
        private ConnectionConfig _connectionConfig;
        private IPEndPoint _connectEndpoint;
        private IPEndPoint _directEndpoint;
        private bool _pollNatEvent = false;
        private bool _stopped;

        // Client: the host connection, and the deadlines checked in ProcessEvents
        private NetPeer _serverPeer;
        private readonly Stopwatch _natWait = new Stopwatch();
        private readonly Stopwatch _connectWait = new Stopwatch();
        private Task<ResolvedEndpoints> _resolveTask;

        // Client: encrypts the connection to the host. The key made from the typed password is slow to make, so that
        // happens in the background, and the join check is sent once it's there.
        private SecureLink _link;
        private Task<byte[]> _passwordTask;
        private bool _linkBroken;

        // Host: the salt and key for this session's password (null without one)
        private readonly byte[] _salt = SecureLink.NewSalt();

        // Host: every accepted connection (PeerState in Tag), joining or registered
        private readonly HashSet<NetPeer> _peers = new HashSet<NetPeer>();
        private readonly Stopwatch _sinceSweep = Stopwatch.StartNew();

        public event OnNatHolePunchSuccessful NatHolePunchSuccessfulEvent;
        public event OnNatHolePunchFailed NatHolePunchFailedEvent;
        public event OnClientConnectSuccessful ClientConnectSuccessfulEvent;
        public event OnClientConnectFailed ClientConnectFailedEvent;
        public event OnClientDisconnect ClientDisconnectEvent;
        public event OnClientSetupFailed ClientSetupFailedEvent;

        public NetworkManager()
        {
            // Set up network items
            EventBasedNetListener listener = new EventBasedNetListener();
            _netManager = new NetManager(listener)
            {
                NatPunchEnabled = true,
                UnconnectedMessagesEnabled = true,
                MtuDiscovery = true,
                // Must be the same on both sides; see CommandPolicy.DeliveryOf
                ChannelsCount = CommandPolicy.ChannelsCount,
            };
            _apiServer = new ApiServer(_netManager);

            // Listen to events
            listener.NetworkReceiveEvent += ListenerOnNetworkReceiveEvent;
            listener.NetworkErrorEvent += ListenerOnNetworkErrorEvent;
            listener.PeerConnectedEvent += ListenerOnPeerConnectedEvent;
            listener.PeerDisconnectedEvent += ListenerOnPeerDisconnectedEvent;
            listener.NetworkLatencyUpdateEvent += ListenerOnNetworkLatencyUpdateEvent;
            listener.ConnectionRequestEvent += ListenerOnConnectionRequestEvent;
            listener.NetworkReceiveUnconnectedEvent += ListenerOnNetworkReceiveUnconnectedEvent;
        }

        private static bool IsServer => NetworkInterface.Instance.LocalPlayer.PlayerType == PlayerType.SERVER;

        private static bool IsClient => NetworkInterface.Instance.LocalPlayer.PlayerType == PlayerType.CLIENT;

        public bool InitConnect(ConnectionConfig connectionConfig)
        {
            Log.Trace("NetworkManager: InitConnect");

            // The address the player typed stays out of the log
            Log.Info(connectionConfig.IsTokenBased()
                ? "Initialize connect to a server from the server list..."
                : "Initialize connect to a server by address...");

            _connectionConfig = connectionConfig;

            bool result = _netManager.Start();
            if (!result)
            {
                Log.Error("The client failed to start.");
                return false;
            }

            return true;
        }

        private class ResolvedEndpoints
        {
            public IPEndPoint Direct;
            public IPEndPoint Api;
            public bool DirectFailed;
        }

        /// <summary>
        ///     Starts the NAT introduction. The name lookups (the typed host name and the API server) run in the
        ///     background, as they block; <see cref="ProcessEvents" /> carries on once they're done, or raises
        ///     <see cref="ClientSetupFailedEvent" /> when the typed address can't be resolved.
        /// </summary>
        public bool SetupNatConnect()
        {
            Log.Trace("NetworkManager: Setting up NAT connect");

            bool tokenBased = _connectionConfig.IsTokenBased();
            string host = _connectionConfig.HostAddress?.Trim();
            int port = _connectionConfig.Port;
            if (!tokenBased && string.IsNullOrEmpty(host))
            {
                return false;
            }

            string apiServer = Mod.Instance.Settings.ApiServer;
            int apiPort = Mod.Instance.Settings.GetApiServerPort();
            _resolveTask = Task.Run(() =>
            {
                var resolved = new ResolvedEndpoints();
                if (!tokenBased)
                {
                    try
                    {
                        resolved.Direct = IPUtil.CreateIPEndPoint(host, port);
                    }
                    catch
                    {
                        resolved.DirectFailed = true;
                    }
                }

                try
                {
                    resolved.Api = IPUtil.CreateIP4EndPoint(apiServer, apiPort);
                }
                catch
                {
                    // Without the API server only a direct connect is possible
                }

                return resolved;
            });

            return true;
        }

        private void ContinueNatConnect(ResolvedEndpoints resolved)
        {
            if (resolved == null || resolved.DirectFailed)
            {
                ClientSetupFailedEvent?.Invoke();
                return;
            }

            _directEndpoint = resolved.Direct;
            _pollNatEvent = true;

            EventBasedNatPunchListener natPunchListener = new EventBasedNatPunchListener();

            // Callback on for each possible IP address to connect to the server.
            // Can potentially be called multiple times (local and public IP address).
            natPunchListener.NatIntroductionSuccess += (point, type, token) =>
            {
                Log.Debug("NAT hole punch successful");
                _pollNatEvent = false;
                _connectEndpoint = point;
                bool? eventResult = NatHolePunchSuccessfulEvent?.Invoke();
                if (eventResult != null && eventResult.Value)
                {
                    _natWait.Reset();
                }
            };

            string connect = "";
            if (_connectionConfig.IsTokenBased())
            {
                connect = "token:" + _connectionConfig.Token;
            }
            else if (_directEndpoint != null)
            {
                // With the port, so the API server can tell apart two hosts behind the same address
                connect = "ip:" + _directEndpoint;
            }

            // Register listener and send request to global server
            _netManager.NatPunchModule.Init(natPunchListener);
            _natWait.Restart();
            if (resolved.Api == null)
            {
                Log.Warn($"Could not resolve the API server {Mod.Instance.Settings.ApiServer}, trying a direct connect");
                return;
            }

            try
            {
                Log.Trace("NetworkManager: Start NAT hole punch");
                _netManager.NatPunchModule.SendNatIntroduceRequest(resolved.Api, connect);
            }
            catch (Exception e)
            {
                Log.Warn(
                    $"Could not send NAT introduction request to API server at {Mod.Instance.Settings.ApiServer}:{Mod.Instance.Settings.ApiServerPort}: {e.Message}");
            }
        }

        public bool Connect()
        {
            if (_connectEndpoint == null)
            {
                Log.Warn("No valid endpoint to connect to.");
                return false;
            }

            Log.Debug("Connecting to the server");

            try
            {
                _connectWait.Restart();
                _netManager.Connect(_connectEndpoint, ConnectionKey);
            }
            catch (Exception ex)
            {
                // A warning, not an error: errors pop up in the game, and this one would show the address
                Log.Warn($"Failed to connect to the server: {ex.GetType().Name}");
                _connectWait.Reset();
                return false;
            }

            return true;
        }

        public string GetConnectionPassword()
        {
            return _connectionConfig?.Password;
        }

        /// <summary>
        ///     The key for the password proofs, or null without a password.
        /// </summary>
        public byte[] PasswordKey { get; private set; }

        /// <summary>
        ///     Client: the encryption of the connection to the host; null while there is none.
        /// </summary>
        public SecureLink Link => _link != null && _link.Ready ? _link : null;

        private void ListenerOnNetworkReceiveEvent(NetPeer peer, NetPacketReader reader, byte channel,
            DeliveryMethod deliveryMethod)
        {
            // Nothing a peer sends may throw out of PollEvents: that would skip the rest of this frame's events
            try
            {
                if (IsServer)
                {
                    ReceiveOnServer(peer, reader, deliveryMethod, channel);
                }
                else if (IsClient)
                {
                    ReceiveOnClient(peer, reader, deliveryMethod, channel);
                }
            }
            catch (Exception e)
            {
                PeerState state = peer.Tag as PeerState;
                string who = state?.Player != null ? $"player {state.Player.PlayerId}" : IsServer ? "a joining peer" : "the host";
                RateLimitedLog.Warn("receive:" + e.GetType().Name,
                    $"Could not handle a message from {who}: {e.GetType().Name}: {e.Message}");
                if (IsServer)
                {
                    Strike(peer, state);
                }
            }
        }

        // LiteNetLib keeps messages in order per delivery method and channel, so the encryption counts each pair by itself
        public static byte StreamOf(DeliveryMethod method, byte channel) => (byte)(((byte)method << 4) | (channel & 15));

        private static MessageOrder OrderOf(DeliveryMethod method)
        {
            switch (method)
            {
                case DeliveryMethod.ReliableOrdered:
                    return MessageOrder.Each;
                case DeliveryMethod.Sequenced:
                case DeliveryMethod.ReliableSequenced:
                    return MessageOrder.Newest;
                default:
                    return MessageOrder.Any;
            }
        }

        private static byte[] Open(SecureLink link, NetPacketReader reader, DeliveryMethod method, byte channel) =>
            link.Open(reader.RawData, reader.Position, reader.AvailableBytes, StreamOf(method, channel), OrderOf(method));

        private static void Skip(SecureLink link, NetPacketReader reader, DeliveryMethod method, byte channel) =>
            link.Skip(reader.RawData, reader.Position, reader.AvailableBytes, StreamOf(method, channel), OrderOf(method));

        /// <summary>
        ///     Host: the messages that set up the encryption, before anything else is read from a connection.
        /// </summary>
        private static void SetUpLink(NetPeer peer, PeerState state, NetPacketReader reader)
        {
            byte[] data = reader.AvailableBytes <= CommandPolicy.MaxPendingPacketBytes ? reader.GetRemainingBytes() : Array.Empty<byte>();
            if (!SecureLink.IsHandshake(data))
            {
                // Up to 1.1.3 the join check came first, in the clear
                Disconnect(peer, "The host has a newer version of CS2M. Update yours to join.");
                return;
            }

            if (!state.Link.Handshake(data, out byte[] reply))
            {
                Disconnect(peer, "The connection could not be encrypted. Check that you and the host have the same version of CS2M.");
                return;
            }

            if (reply != null)
            {
                peer.Send(reply, CommandPolicy.EditChannel, DeliveryMethod.ReliableOrdered);
            }
        }

        private void ReceiveOnServer(NetPeer peer, NetPacketReader reader, DeliveryMethod method, byte channel)
        {
            if (!(peer.Tag is PeerState state))
            {
                // Every accepted peer gets a state; anything else shouldn't be here
                peer.Disconnect();
                return;
            }

            if (!state.Link.Ready)
            {
                SetUpLink(peer, state, reader);
                return;
            }

            int size = reader.AvailableBytes;
            if (!state.Registered)
            {
                // Before the join check passes, the only thing a peer may send is a small PreconditionsCheck
                if (size > CommandPolicy.MaxPendingPacketBytes)
                {
                    RateLimitedLog.Warn("pending-size", $"Disconnected a joining peer that sent {size} bytes before joining");
                    Disconnect(peer, "Invalid join request");
                    return;
                }

                if (!state.Messages.TryTake(50))
                {
                    // A dozen messages before joining is already more than a real client ever sends
                    Disconnect(peer, "Invalid join request");
                    return;
                }

                byte[] opened = Open(state.Link, reader, method, channel);
                if (opened == null)
                {
                    Disconnect(peer, "Invalid join request");
                    return;
                }

                CommandBase first = CommandInternal.Instance.Deserialize(opened);
                if (state.Request == null && first is PreconditionsCheckCommand check &&
                    CommandInternal.Instance.GetCommandHandler(typeof(PreconditionsCheckCommand)) is PreconditionsCheckHandler checkHandler)
                {
                    checkHandler.HandleOnServer(check, peer, state, JoinGuard, NetworkInterface.Instance.JoinLimiter, PasswordKey);
                }
                else
                {
                    RateLimitedLog.Warn("pending-cmd", $"Dropped {first?.GetType().Name ?? "null"} from a peer that hasn't joined");
                    Strike(peer, state);
                }

                return;
            }

            int playerId = state.Player.PlayerId;
            if (size > CommandPolicy.MaxJoinerPacketBytes)
            {
                RateLimitedLog.Warn($"size:{playerId}", $"Dropped a {size} byte message from player {playerId}: too big");
                Skip(state.Link, reader, method, channel);
                Strike(peer, state);
                return;
            }

            // Bigger messages cost more, so a flood of large ones runs dry sooner
            if (!state.Messages.TryTake(1 + size / 8192.0))
            {
                state.RateDrops++;
                Skip(state.Link, reader, method, channel);
                RateLimitedLog.Warn($"rate:{playerId}", $"Player {playerId} sends too fast, dropping messages");
                if (state.RateDrops >= MaxRateDrops)
                {
                    Disconnect(peer, "You sent too many messages");
                }

                return;
            }

            byte[] message = Open(state.Link, reader, method, channel);
            if (message == null)
            {
                // Messages where only the newest counts can do without this one; after any other the two sides differ
                if (method == DeliveryMethod.Sequenced)
                {
                    Strike(peer, state);
                }
                else
                {
                    Disconnect(peer, MessageChanged);
                }

                return;
            }

            CommandBase command = CommandInternal.Instance.Deserialize(message);
            Type type = command?.GetType();
            if (!CommandPolicy.IsJoinerCommand(type))
            {
                // Host-only (world transfer, simulation results, money, join replies...) or unknown. No strike:
                // dropping it is enough, and a sync system that sends one by mistake shouldn't get players kicked.
                RateLimitedLog.Warn($"hostonly:{type?.Name}",
                    $"Dropped {type?.Name ?? "null"} from player {playerId}: only the host sends it");
                return;
            }

            if (size > CommandPolicy.MaxBytesFromJoiner(type))
            {
                RateLimitedLog.Warn($"size:{type.Name}", $"Dropped a {size} byte {type.Name} from player {playerId}: too big");
                Strike(peer, state);
                return;
            }

            CommandHandler handler = CommandInternal.Instance.GetCommandHandler(type);
            if (handler == null)
            {
                RateLimitedLog.Warn($"nohandler:{type.Name}", $"Dropped {type.Name}: no handler");
                return;
            }

            // The sender is who the connection says, never what the message says
            command.SenderId = playerId;
            if (!JoinerInput.Prepare(command, state))
            {
                return;
            }

            Permission needed = Permissions.Needed(command);
            if (!NetworkInterface.Instance.Permissions.Accepts(state.Player.Identity, needed))
            {
                // Their own game already stops them, so this is a change that slipped through or a changed game
                RateLimitedLog.Warn($"permission:{playerId}", $"Refused {type.Name} from player {playerId}: the host doesn't allow {needed}");
                if (state.RefusalNotices.TryTake())
                {
                    NetworkInterface.Instance.SendPermissions(state.Player, needed);
                }

                return;
            }

            string refused = DlcGuard.FindRefused(command, state.ExtraDlcs);
            if (refused != null)
            {
                RateLimitedLog.Warn($"dlc:{playerId}", $"Refused {type.Name} from player {playerId}: this game doesn't have {refused}");
                if (state.RefusalNotices.TryTake())
                {
                    SendToClient(peer, new ChatMessageCommand
                    {
                        Username = NetworkInterface.Instance.LocalPlayer.Username,
                        Message = "Your last change uses something the host's game doesn't have, so only you can see it. Remove it, or use Resync."
                    });
                }

                return;
            }

            Log.Trace($"NetworkManager: received {type.Name} from player {playerId}");
            handler.Parse(command);

            // The host is the hub: pass player actions on to the other joiners (only once the host applied it)
            if (handler.RelayOnServer)
            {
                SendToAllClientsExcept(peer, command);
            }
        }

        private void ReceiveOnClient(NetPeer peer, NetPacketReader reader, DeliveryMethod method, byte channel)
        {
            // A joiner only listens to the host it connected to
            if (_serverPeer == null || !ReferenceEquals(peer, _serverPeer))
            {
                return;
            }

            if (!_link.Ready)
            {
                if (!_link.Handshake(reader.GetRemainingBytes(), out byte[] reply))
                {
                    Log.Warn("The host didn't encrypt the connection");
                    _connectWait.Reset();
                    ClientConnectFailedEvent?.Invoke();
                    return;
                }

                peer.Send(reply, CommandPolicy.EditChannel, DeliveryMethod.ReliableOrdered);
                string password = GetConnectionPassword();
                byte[] salt = _link.Salt;
                _passwordTask = Task.Run(() => string.IsNullOrEmpty(password) ? null : PasswordProof.MakeKey(password, salt));
                return;
            }

            int size = reader.AvailableBytes;
            if (size > CommandPolicy.MaxHostPacketBytes)
            {
                RateLimitedLog.Warn("host-size", $"Dropped a {size} byte message from the host: too big");
                Skip(_link, reader, method, channel);
                return;
            }

            byte[] message = Open(_link, reader, method, channel);
            if (message == null)
            {
                RateLimitedLog.Warn("host-open", "Dropped a message that isn't from the host or was changed on its way");
                if (method != DeliveryMethod.Sequenced)
                {
                    // Something is missing now. Closing it here makes the mod join again
                    _linkBroken = true;
                    peer.Disconnect();
                }

                return;
            }

            CommandBase command = CommandInternal.Instance.Deserialize(message);
            Type type = command?.GetType();
            CommandHandler handler = type != null ? CommandInternal.Instance.GetCommandHandler(type) : null;
            if (handler == null)
            {
                RateLimitedLog.Warn($"nohandler:{type?.Name}", $"Dropped {type?.Name ?? "null"} from the host: no handler");
                return;
            }

            // The host never relays host-only commands, so one carrying another player's id is forged
            if (CommandPolicy.IsHostOnly(type) && command.SenderId != NetworkInterface.HostPlayerId)
            {
                RateLimitedLog.Warn($"relayed:{type.Name}", $"Dropped {type.Name} relayed from player {command.SenderId}");
                return;
            }

            Log.Trace($"NetworkManager: received {type.Name} from {command.SenderId}");
            handler.Parse(command);
        }

        /// <summary>
        ///     Counts a bad message against a peer and disconnects it after too many.
        /// </summary>
        private static void Strike(NetPeer peer, PeerState state)
        {
            if (state == null)
            {
                return;
            }

            state.Strikes++;
            if (state.Strikes == PeerState.MaxStrikes)
            {
                Disconnect(peer, "You sent too many invalid messages");
            }
        }

        /// <summary>
        ///     Closes a connection, telling the other side why (shown to a kicked player once).
        /// </summary>
        public static void Disconnect(NetPeer peer, string reason)
        {
            PeerState state = peer.Tag as PeerState;
            Log.Info(state?.Player != null
                ? $"Disconnecting player {state.Player.PlayerId} ({state.Player.Username}): {reason}"
                : $"Disconnecting a joining peer: {reason}");
            var writer = new NetDataWriter();
            writer.Put(reason);
            peer.Disconnect(writer);
        }

        public void SendToAllClientsExcept(NetPeer exclude, CommandBase message)
        {
            SendToRegistered(message, exclude);
        }

        /// <summary>
        ///     Sends to every player who passed the join check. Connections that are still joining get nothing.
        /// </summary>
        private void SendToRegistered(CommandBase message, NetPeer exclude)
        {
            byte[] data = null;
            CommandPolicy.DeliveryOf(message.GetType(), out DeliveryMethod method, out byte channel);
            foreach (NetPeer peer in _peers)
            {
                if (!ReferenceEquals(peer, exclude) && peer.Tag is PeerState { Registered: true })
                {
                    data ??= CommandInternal.Instance.Serialize(message);
                    Send(peer, ((PeerState)peer.Tag).Link, data, method, channel);
                }
            }
        }

        private static void Send(NetPeer peer, SecureLink link, byte[] data, DeliveryMethod method, byte channel)
        {
            // Sequenced packets can't be split: anything too big for one goes the reliable way
            if (method != DeliveryMethod.ReliableOrdered && data.Length + SecureLink.Overhead > peer.GetMaxSinglePacketSize(method))
            {
                method = DeliveryMethod.ReliableOrdered;
                channel = CommandPolicy.EditChannel;
            }

            peer.Send(link.Seal(data, StreamOf(method, channel)), channel, method);
        }

        private void ListenerOnPeerConnectedEvent(NetPeer peer)
        {
            Log.Trace("NetworkManager: OnPeerConnectedEvent");
            if (IsClient)
            {
                if (_serverPeer != null)
                {
                    // Only the one connection we made
                    peer.Disconnect();
                    return;
                }

                _serverPeer = peer;
                _connectWait.Restart();
                _link = SecureLink.ForJoiner(out byte[] hello);
                peer.Send(hello, CommandPolicy.EditChannel, DeliveryMethod.ReliableOrdered);
            }
            // Host: the registration deadline is checked in ProcessEvents (SweepPending)
        }

        private void ListenerOnPeerDisconnectedEvent(NetPeer peer, DisconnectInfo disconnectInfo)
        {
            Log.Trace($"NetworkManager: OnPeerDisconnectedEvent [{disconnectInfo.Reason}]");
            if (IsClient)
            {
                if (_serverPeer != null && !ReferenceEquals(peer, _serverPeer))
                {
                    return;
                }

                bool mayReconnect = _linkBroken || IsConnectionLoss(disconnectInfo.Reason);

                // A kick or ban carries its reason as a string
                if (disconnectInfo.Reason == DisconnectReason.RemoteConnectionClose ||
                    disconnectInfo.Reason == DisconnectReason.ConnectionRejected)
                {
                    try
                    {
                        if (disconnectInfo.AdditionalData != null && disconnectInfo.AdditionalData.AvailableBytes > 0)
                        {
                            string reason = disconnectInfo.AdditionalData.GetString(200);
                            mayReconnect = reason == SessionFull || reason == HostBusy || reason == JoinTimedOut ||
                                           reason == JoinedTooOften || reason == MessageChanged;
                            if (reason == JoinTimedOut && Link == null)
                            {
                                // A host up to 1.1.3 doesn't answer the first message at all
                                reason = "The host has an older version of CS2M. You both need the same one.";
                            }

                            NetworkInterface.DisconnectNotice = TextRules.CleanChat(reason, 200);
                        }
                    }
                    catch (Exception)
                    {
                        // A plain disconnect has no reason
                    }
                }

                _serverPeer = null;
                _link = null;
                _passwordTask = null;
                _linkBroken = false;
                _connectWait.Reset();
                ClientDisconnectEvent?.Invoke(mayReconnect);
            }
            else if (IsServer)
            {
                _peers.Remove(peer);
                NetworkInterface.Instance.ForgetJoinRequest(peer.Tag as PeerState);
                RemotePlayer player = (peer.Tag as PeerState)?.Player;
                player?.HandleDisconnect();
                NetworkInterface.Instance.PlayerDisconnected(player);
            }
        }

        /// <summary>
        ///     Whether the connection broke, rather than being closed by the host (stopped, kicked, banned).
        /// </summary>
        private static bool IsConnectionLoss(DisconnectReason reason)
        {
            switch (reason)
            {
                case DisconnectReason.Timeout:
                case DisconnectReason.ConnectionFailed:
                case DisconnectReason.HostUnreachable:
                case DisconnectReason.NetworkUnreachable:
                case DisconnectReason.UnknownHost:
                // The host had already dropped us when our side came back
                case DisconnectReason.PeerNotFound:
                    return true;
                default:
                    return false;
            }
        }

        private void ListenerOnNetworkErrorEvent(IPEndPoint endpoint, SocketError socketError)
        {
            // A warning: errors pop up in the game, and the address must never be shown there or logged
            RateLimitedLog.Warn("socket:" + socketError, $"Network error: {socketError}");
        }

        private void ListenerOnNetworkLatencyUpdateEvent(NetPeer peer, int latency)
        {
            if (peer.Tag is PeerState { Player: { } player })
            {
                player.Latency = latency;
            }
        }

        private void ListenerOnNetworkReceiveUnconnectedEvent(IPEndPoint remoteEndPoint, NetPacketReader reader,
            UnconnectedMessageType messageType)
        {
            // Only the API server talks to us this way (the port check result)
            if (messageType != UnconnectedMessageType.BasicMessage || !_apiServer.IsApiServer(remoteEndPoint) ||
                reader.AvailableBytes > MaxUnconnectedBytes)
            {
                return;
            }

            try
            {
                ApiCommandBase command = ApiCommand.Instance.Deserialize(reader.GetRemainingBytes());
                Log.Debug($"Received {command.GetType().Name} from API server");
                ApiCommand.Instance.GetApiCommandHandler(command.GetType())?.Parse(command);
            }
            catch (Exception e)
            {
                RateLimitedLog.Warn("api-read", $"Could not read message from API server: {e.Message}");
            }
        }

        private void ListenerOnConnectionRequestEvent(ConnectionRequest request)
        {
            Log.Trace("NetworkManager: OnConnectionRequestEvent");
            // A joiner never accepts connections: it only talks to the host it connected to
            if (!IsServer)
            {
                request.Reject();
                return;
            }

            IPAddress address = request.RemoteEndPoint.Address;
            string key = address.ToString();
            if (NetworkInterface.Instance.Bans.HasAddress(key))
            {
                Log.Info("Connection refused: banned by the host");
                Reject(request, Banned);
                return;
            }

            if (JoinGuard.IsBlocked(key, out int minutes))
            {
                RateLimitedLog.Warn("blocked", "Connection refused: too many failed join attempts from that address");
                Reject(request, $"Too many failed join attempts. Try again in {minutes} minute(s).");
                return;
            }

            // Those waiting to be let in have their own limit (NetworkInterface.PlayerWantsToJoin)
            int pending = _peers.Count(p => p.Tag is PeerState { Registered: false, Request: null });
            int pendingHere = _peers.Count(p => p.Tag is PeerState { Registered: false, Request: null } s && s.Address == key);
            int maxPlayers = ApiServer.GetMaxPlayers();
            // The host counts as one; joining peers hold a slot too, so a burst can't overfill the session
            if (_peers.Count >= MaxPeers || (maxPlayers > 0 && 1 + _peers.Count >= maxPlayers))
            {
                Log.Info("Connection refused: the session is full");
                Reject(request, SessionFull);
                return;
            }

            if (pending >= MaxPendingPeers || pendingHere >= MaxPendingPerAddress)
            {
                RateLimitedLog.Warn("pending-limit", "Connection refused: too many connections still joining");
                Reject(request, HostBusy);
                return;
            }

            NetPeer peer = request.AcceptIfKey(ConnectionKey);
            if (peer != null)
            {
                peer.Tag = new PeerState(key, SecureLink.ForHost(_salt));
                _peers.Add(peer);
            }
        }

        private static void Reject(ConnectionRequest request, string reason)
        {
            var writer = new NetDataWriter();
            writer.Put(reason);
            request.Reject(writer);
        }

        /// <summary>
        ///     Host: closes connections that didn't pass the join check in time, or that the host didn't answer.
        /// </summary>
        private void SweepPending()
        {
            if (_sinceSweep.Elapsed.TotalSeconds < 0.5)
            {
                return;
            }

            _sinceSweep.Restart();
            foreach (NetPeer peer in _peers.ToList())
            {
                if (!(peer.Tag is PeerState { Registered: false } state))
                {
                    continue;
                }

                if (state.Request != null)
                {
                    if (state.Request.Since.Elapsed.TotalSeconds > ApprovalTimeoutSeconds)
                    {
                        Disconnect(peer, "The host didn't answer");
                    }
                }
                else if (state.Connected.Elapsed.TotalSeconds > RegisterTimeoutSeconds)
                {
                    Log.Info($"A joining peer did not register within {RegisterTimeoutSeconds} seconds");
                    Disconnect(peer, JoinTimedOut);
                    _peers.Remove(peer);
                }
            }
        }

        public delegate bool OnNatHolePunchSuccessful();

        public delegate bool OnNatHolePunchFailed();

        public delegate bool OnClientConnectSuccessful();

        public delegate bool OnClientConnectFailed();

        public delegate bool OnClientDisconnect(bool mayReconnect);

        public delegate bool OnClientSetupFailed();

        public void ProcessEvents()
        {
            if (_stopped)
            {
                return;
            }

            // The event handlers below can end the session (which calls Stop), so check _stopped after each
            try
            {
                if (_resolveTask != null && _resolveTask.IsCompleted)
                {
                    Task<ResolvedEndpoints> task = _resolveTask;
                    _resolveTask = null;
                    ContinueNatConnect(task.Status == TaskStatus.RanToCompletion ? task.Result : null);
                }

                if (!_stopped && _pollNatEvent)
                {
                    _netManager.NatPunchModule.PollEvents();
                }

                if (!_stopped && _natWait.IsRunning && _natWait.Elapsed.TotalSeconds > NatTimeoutSeconds)
                {
                    _natWait.Reset();
                    Log.Debug("NAT hole punch failed, trying direct connect");
                    _pollNatEvent = false;
                    _connectEndpoint = _directEndpoint;
                    NatHolePunchFailedEvent?.Invoke();
                }

                if (!_stopped && _passwordTask != null && _passwordTask.IsCompleted)
                {
                    PasswordKey = _passwordTask.Status == TaskStatus.RanToCompletion ? _passwordTask.Result : null;
                    _passwordTask = null;
                    _connectWait.Reset();
                    ClientConnectSuccessfulEvent?.Invoke();
                }

                if (!_stopped && _connectWait.IsRunning && _connectWait.Elapsed.TotalSeconds >
                    (_serverPeer != null ? LinkTimeoutSeconds : ConnectTimeoutSeconds))
                {
                    _connectWait.Reset();
                    Log.Debug("Connecting to the server timed out");
                    ClientConnectFailedEvent?.Invoke();
                }

                if (!_stopped)
                {
                    _netManager.PollEvents();
                }

                if (!_stopped && IsServer)
                {
                    SweepPending();
                }
            }
            catch (Exception e)
            {
                RateLimitedLog.Warn("poll", $"Network update failed: {e.GetType().Name}: {e.Message}");
            }

            if (_stopped)
            {
                return;
            }

            try
            {
                // Trigger keepalive to api server
                _apiServer.KeepAlive();
            }
            catch (Exception e)
            {
                RateLimitedLog.Warn("keepalive", $"API server keep-alive failed: {e.Message}");
            }
        }

        public void SendToAllClients(CommandBase message)
        {
            SendToRegistered(message, null);
            Log.Trace($"Sending {message.GetType().Name} to all clients");
        }

        public void SendToClient(NetPeer peer, CommandBase message)
        {
            byte[] data = CommandInternal.Instance.Serialize(message);
            CommandPolicy.DeliveryOf(message.GetType(), out DeliveryMethod method, out byte channel);
            Send(peer, ((PeerState)peer.Tag).Link, data, method, channel);

            RemotePlayer player = (peer.Tag as PeerState)?.Player;
            Log.Debug($"Sending {message.GetType().Name} to {(player != null ? $"player {player.PlayerId}" : "a joining peer")}");
        }

        public void SendToServer(CommandBase message)
        {
            NetPeer server = _serverPeer;
            if (server == null || server.ConnectionState != ConnectionState.Connected || Link == null)
            {
                Log.Debug($"Not connected to the server, dropping {message.GetType().Name}");
                return;
            }

            byte[] data = CommandInternal.Instance.Serialize(message);
            CommandPolicy.DeliveryOf(message.GetType(), out DeliveryMethod method, out byte channel);
            Send(server, Link, data, method, channel);

            Log.Trace($"Sending {message.GetType().Name} to server");
        }

        public void SendToApiServer(ApiCommandBase message)
        {
            _apiServer.SendCommand(message);
            Log.Debug($"Sending {message.GetType().Name} to api server");
        }

        public bool StartServer(ConnectionConfig connectionConfig)
        {
            _connectionConfig = connectionConfig;

            // Let the user know that we are trying to start the server
            Log.Info($"Attempting to start server on port {_connectionConfig.Port}...");

            if (!string.IsNullOrEmpty(_connectionConfig.Password))
            {
                PasswordKey = PasswordProof.MakeKey(_connectionConfig.Password, _salt);
            }

            // Attempt to start the server
            bool result = _netManager.Start(_connectionConfig.Port);

            // If the server has not started, tell the user and return false.
            if (!result)
            {
                Log.Error("The server failed to start.");
                Stop(); // Make sure the server is fully stopped
                return false;
            }

            //TODO: NAT UPnP open Port

            // Update the console to let the user know the server is running
            Log.Info("The server has started.");
            Chat.Instance.PrintGameMessage("CS2M.NetworkManager.ServerStarted".Translate());

            // The host punches back by itself when the API server introduces a joiner. The listener and polling
            // only drain the module's event queue, which would otherwise grow with every join.
            _netManager.NatPunchModule.Init(new EventBasedNatPunchListener());
            _pollNatEvent = true;

            // Register with the API server (server browser, joining by token) and check the port from outside
            _apiServer.Start(_connectionConfig);

            return true;
        }

        public void Stop()
        {
            _stopped = true;
            _natWait.Reset();
            _connectWait.Reset();
            _resolveTask = null;
            _passwordTask = null;
            _apiServer.Stop();
            _netManager.Stop();
            _peers.Clear();
            _serverPeer = null;
            Log.Info("NetworkManager stopped.");
        }
    }
}
