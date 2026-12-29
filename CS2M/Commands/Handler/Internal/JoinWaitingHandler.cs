using CS2M.API.Commands;
using CS2M.Commands.Data.Internal;
using CS2M.Networking;

namespace CS2M.Commands.Handler.Internal
{
    public class JoinWaitingHandler : CommandHandler<JoinWaitingCommand>
    {
        public JoinWaitingHandler()
        {
            TransactionCmd = false;
            RelayOnServer = false;
        }

        protected override void Handle(JoinWaitingCommand command)
        {
            NetworkInterface.Instance.LocalPlayer.WaitingForHost();
        }
    }
}
