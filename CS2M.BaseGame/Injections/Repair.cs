using CS2M.BaseGame.Commands;
using CS2M.BaseGame.Systems;

namespace CS2M.BaseGame.Injections
{
    // joiner to host only
    public class RepairRequestHandler : GuardedHandler<RepairRequestCommand>
    {
        protected override bool Validate(RepairRequestCommand command) => CommandValidation.Validate(command);
        protected override void Apply(RepairRequestCommand command) => CityRepairSystem.Pending.Enqueue(command);
    }

    // joiner to host only
    public class RepairPartsRequestHandler : GuardedHandler<RepairPartsRequestCommand>
    {
        protected override bool Validate(RepairPartsRequestCommand command) => CommandValidation.Validate(command);
        protected override void Apply(RepairPartsRequestCommand command) => CityRepairSystem.Pending.Enqueue(command);
    }

    // host to joiners only
    public class RepairListHandler : GuardedHandler<RepairListCommand>
    {
        protected override bool Validate(RepairListCommand command) => CommandValidation.Validate(command);
        protected override void Apply(RepairListCommand command) => CityRepairSystem.Pending.Enqueue(command);
    }

    // host to joiners only
    public class RepairPartsHandler : GuardedHandler<RepairPartsCommand>
    {
        protected override bool Validate(RepairPartsCommand command) => CommandValidation.Validate(command);
        protected override void Apply(RepairPartsCommand command) => CityRepairSystem.Pending.Enqueue(command);
    }
}
