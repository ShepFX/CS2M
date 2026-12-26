using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Colossal.Serialization.Entities;
using Game;
using Game.Simulation;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Keeps pause and game speed the same for everyone.
    /// </summary>
    public partial class SpeedSyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<SpeedCommand> Pending = new InboundQueue<SpeedCommand>("SpeedSyncSystem", 64, 16);

        private const float HostRepeat = 5f;

        // The game sets its own speed (paused or running) shortly after a city has loaded
        private const float SettleTime = 2f;

        private SimulationSystem _simulationSystem;
        private float _known = -1f;
        private float _lastHostSend;
        private float _loadedAt = float.NegativeInfinity;

        protected override void OnCreate()
        {
            base.OnCreate();
            _simulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            _known = -1f;
            _loadedAt = UnityEngine.Time.realtimeSinceStartup;
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole == MultiplayerRole.None)
            {
                _known = -1f;
                return;
            }

            float now = UnityEngine.Time.realtimeSinceStartup;
            bool settling = Command.CurrentRole == MultiplayerRole.Client && now - _loadedAt < SettleTime;
            while (Pending.TryDequeue(out SpeedCommand command))
            {
                if (settling)
                {
                    // The host repeats its speed every few seconds
                    continue;
                }

                try
                {
                    if (command.Speed != _simulationSystem.selectedSpeed)
                    {
                        _simulationSystem.selectedSpeed = command.Speed;
                        BaseGameLog.Info($"Game speed set to {command.Speed} by another player");
                    }

                    // The game ignores speed changes while it's still loading; then wait for the host's next one
                    _known = _simulationSystem.selectedSpeed == command.Speed ? command.Speed : -1f;
                }
                catch (System.Exception e)
                {
                    Inbound.Failed(nameof(SpeedSyncSystem), e);
                }
            }

            float speed = _simulationSystem.selectedSpeed;
            // A joiner's city starts paused or running depending on their own settings. That isn't a change they
            // made, so a joiner follows the host's speed first and only shares changes after that.
            bool following = Command.CurrentRole == MultiplayerRole.Client && _known < 0f;
            bool changedHere = speed != _known && !following;
            if (changedHere && Permissions.Block(Permission.Speed))
            {
                _simulationSystem.selectedSpeed = _known;
                return;
            }

            bool hostRepeat = Command.CurrentRole == MultiplayerRole.Server && now - _lastHostSend > HostRepeat;
            if (changedHere || hostRepeat)
            {
                Command.SendToAll?.Invoke(new SpeedCommand { Speed = speed });
                _known = speed;
                if (Command.CurrentRole == MultiplayerRole.Server)
                {
                    _lastHostSend = now;
                }
            }
        }
    }
}
