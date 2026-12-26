using CS2M.BaseGame.Commands;
using CS2M.BaseGame.Systems;

namespace CS2M.BaseGame.Injections
{
    // host to joiners only
    public class HazardsHandler : GuardedHandler<HazardsCommand>
    {
        protected override bool Validate(HazardsCommand command) => CommandValidation.Validate(command);
        protected override void Apply(HazardsCommand command) => HazardSyncSystem.Pending.Enqueue(command);
    }

    public class DisastersHandler : GuardedHandler<DisastersCommand>
    {
        protected override bool Validate(DisastersCommand command) => CommandValidation.Validate(command);
        protected override void Apply(DisastersCommand command) => DisasterSyncSystem.Pending.Enqueue(command);
    }

    // from any player
    public class RebuildHandler : GuardedHandler<RebuildCommand>
    {
        protected override bool Validate(RebuildCommand command) => CommandValidation.Validate(command);
        protected override void Apply(RebuildCommand command) => HazardSyncSystem.Pending.Enqueue(command);
    }
}
