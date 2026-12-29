using System.Collections.Generic;
using System.Linq;
using CS2M.API.Commands;
using CS2M.BaseGame;
using CS2M.Commands.Data.Internal;
using CS2M.Mods;
using CS2M.Networking;
using CS2M.Util;
using LiteNetLib;

namespace CS2M.Commands.Handler.Internal
{
    public class PreconditionsCheckHandler : CommandHandler<PreconditionsCheckCommand>
    {
        // The lists in a check are compared against ours; anything longer than this isn't a real client
        private const int MaxListEntries = 1024;

        public PreconditionsCheckHandler()
        {
            TransactionCmd = false;
            RelayOnServer = false;
        }

        protected override void Handle(PreconditionsCheckCommand command)
        {
        }

        /// <summary>
        ///     Host: a connection asks to join. Only called for a connection that hasn't passed yet
        ///     (NetworkManager drops it otherwise), so the city is sent at most once per join, and only after
        ///     the host let them in.
        /// </summary>
        public void HandleOnServer(PreconditionsCheckCommand command, NetPeer peer, PeerState state, JoinGuard guard,
            JoinLimiter limiter, byte[] passwordKey)
        {
            if (state.Registered || state.Request != null)
            {
                return;
            }

            Log.Debug("Received Preconditions Check from a joining peer");

            string identity = PlayerIdentity.Verify(command.PlayerKey, command.PlayerSignature, state.Link.Binding);
            if (identity == null)
            {
                guard.RecordFailure(state.Address);
                NetworkManager.Disconnect(peer, "Invalid join request");
                return;
            }

            if (NetworkInterface.Instance.Bans.HasPlayer(identity))
            {
                NetworkManager.Disconnect(peer, NetworkManager.Banned);
                return;
            }

            command.Mods = (command.Mods ?? new List<string>()).Take(MaxListEntries).ToList();
            command.DlcIds = (command.DlcIds ?? new List<int>()).Take(MaxListEntries).ToList();
            PreconditionsUtil.Result result = PreconditionsUtil.CheckPreconditions(command);

            // A usable name nobody in the session has (ignoring case); never the mod's own name
            string username = TextRules.ValidUsername(command.Username);
            if (username == null)
            {
                Log.Debug("[Preconditions Check] The username is empty, too long or not allowed.");
                result.Errors |= PreconditionsUtil.Errors.USERNAME_NOT_AVAILABLE;
            }
            else if (NetworkInterface.Instance.IsUsernameTaken(username))
            {
                Log.Debug($"[Preconditions Check] Username '{username}' is already connected.");
                result.Errors |= PreconditionsUtil.Errors.USERNAME_NOT_AVAILABLE;
            }

            // Player limit (the host counts as one): the joiner is told the session is full
            int maxPlayers = CS2M.Networking.ApiServer.GetMaxPlayers();
            if (maxPlayers > 0 && NetworkInterface.Instance.ConnectedPlayerCount >= maxPlayers)
            {
                Log.Info($"[Preconditions Check] A joiner was turned away: the session is full ({maxPlayers} players).");
                result.Errors |= PreconditionsUtil.Errors.SERVER_FULL;
            }

            // Check the password (only if the server has one). The attempt itself is never logged.
            if (passwordKey != null &&
                !PasswordProof.Matches(PasswordProof.FromJoiner(passwordKey, state.Link.Binding), command.PasswordProof))
            {
                Log.Debug("[Preconditions Check] Password check failed.");
                result.Errors |= PreconditionsUtil.Errors.PASSWORD_INCORRECT;
            }

            if (result.Errors == PreconditionsUtil.Errors.NONE)
            {
                guard.RecordSuccess(state.Address);
                state.ExtraDlcs = CompatRules.ExtraDlcs(command.DlcIds, DlcCompat.RequiredDLCsForSync);
                if (!NetworkInterface.Instance.WasLetIn(identity) && limiter.WasRefused(identity, state.Address))
                {
                    NetworkManager.Disconnect(peer, NetworkManager.Refused);
                }
                else if (!limiter.TryJoin(identity, state.Address))
                {
                    Log.Info($"[Preconditions Check] '{username}' was turned away: joined too often in a short while.");
                    NetworkManager.Disconnect(peer, NetworkManager.JoinedTooOften);
                }
                else
                {
                    // Lets them in, or asks the host first
                    NetworkInterface.Instance.PlayerWantsToJoin(peer, state, username, identity);
                }

                return;
            }

            state.FailedChecks++;
            bool blocked = guard.RecordFailure(state.Address);
            NetworkInterface.Instance.LocalPlayer.SendToClient(peer, new PreconditionsErrorCommand()
            {
                Errors = result.Errors,
                ModVersion = VersionUtil.GetModVersion(),
                GameVersion = VersionUtil.GetGameVersion(),
                Mods = ModSupport.Instance.RequiredModsForSync,
                DlcIds = DlcCompat.RequiredDLCsForSync,
            });

            if (blocked || state.FailedChecks >= PeerState.MaxFailedChecks)
            {
                NetworkManager.Disconnect(peer, "Too many failed join attempts");
            }
        }
    }
}
