using CS2M.BaseGame.Commands;
using CS2M.BaseGame.Systems;

namespace CS2M.BaseGame.Injections
{
    // host to joiners only
    public class AlertsHandler : GuardedHandler<AlertsCommand>
    {
        protected override bool Validate(AlertsCommand command) => CommandValidation.Validate(command);
        protected override void Apply(AlertsCommand command) => AlertSyncSystem.Pending.Enqueue(command);
    }
}
