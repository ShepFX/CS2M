using CS2M.BaseGame.Commands;
using CS2M.BaseGame.Systems;

namespace CS2M.BaseGame.Injections
{
    // host to joiners only
    public class FingerprintHandler : GuardedHandler<FingerprintCommand>
    {
        protected override bool Validate(FingerprintCommand command) => CommandValidation.Validate(command);
        protected override void Apply(FingerprintCommand command) => DesyncSystem.Fingerprints.Enqueue(command);
    }

    // joiner to host only
    public class DesyncReportHandler : GuardedHandler<DesyncReportCommand>
    {
        protected override bool Validate(DesyncReportCommand command) => CommandValidation.Validate(command);
        protected override void Apply(DesyncReportCommand command) => DesyncSystem.Reports.Enqueue(command);
    }
}
