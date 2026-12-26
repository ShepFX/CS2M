using CS2M.BaseGame.Commands;
using CS2M.BaseGame.Systems;

namespace CS2M.BaseGame.Injections
{
    public class PingHandler : GuardedHandler<PingCommand>
    {
        protected override bool Validate(PingCommand command) => Inbound.InMap(command.X, command.Y, command.Z);

        protected override void Apply(PingCommand command) => PingSystem.OnRemotePing(command);
    }
}
