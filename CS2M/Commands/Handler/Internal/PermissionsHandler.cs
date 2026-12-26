using CS2M.API;
using CS2M.API.Commands;
using CS2M.API.Networking;
using CS2M.BaseGame;
using CS2M.Commands.Data.Internal;
using CS2M.Networking;
using CS2M.Util;

namespace CS2M.Commands.Handler.Internal
{
    /// <summary>
    ///     Joiner: takes over what the host allows, and says in the chat what changed.
    /// </summary>
    public class PermissionsHandler : CommandHandler<PermissionsCommand>
    {
        public PermissionsHandler()
        {
            TransactionCmd = false;
            RelayOnServer = false;
        }

        protected override void Handle(PermissionsCommand command)
        {
            if (NetworkInterface.Instance.LocalPlayer.PlayerType != PlayerType.CLIENT)
            {
                return;
            }

            Permission before = Permissions.Allowed;
            Permission now = (Permission)command.Allowed & Permission.All;
            Permissions.Allowed = now;
            Tell("CS2M.UI.Permissions.TurnedOff", before & ~now);
            Tell("CS2M.UI.Permissions.TurnedOn", now & ~before);
            if (command.Refused != 0)
            {
                Chat.Instance?.PrintGameMessage("CS2M.UI.Permissions.Refused".Translate());
            }
        }

        private static void Tell(string key, Permission changed)
        {
            foreach (Permission permission in Permissions.Split(changed))
            {
                string name = $"CS2M.UI.Permissions.{permission}".Translate();
                Chat.Instance?.PrintGameMessage(key.Translate().Replace("{WHAT}", name));
            }
        }
    }
}
