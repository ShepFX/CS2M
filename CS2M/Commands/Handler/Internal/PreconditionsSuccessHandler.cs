using CS2M.API.Commands;
using CS2M.BaseGame;
using CS2M.Commands.Data.Internal;
using CS2M.Networking;

namespace CS2M.Commands.Handler.Internal
{
    public class PreconditionsSuccessHandler : CommandHandler<PreconditionsSuccessCommand>
    {
        public PreconditionsSuccessHandler()
        {
            TransactionCmd = false;
            RelayOnServer = false;
        }

        protected override void Handle(PreconditionsSuccessCommand command)
        {
            LocalPlayer player = NetworkInterface.Instance.LocalPlayer;
            if (player.CheckHostPassword(command.PasswordProof))
            {
                HostContent.Set(command.Content);
                player.WaitingToJoin();
            }
        }
    }
}
