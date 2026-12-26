using CS2M.BaseGame.Systems;
using Game;

namespace CS2M.BaseGame.Features
{
    /// <summary>
    ///     Notices when a joiner's city has drifted from the host's, repairs what differs, and offers a resync when
    ///     that doesn't help.
    /// </summary>
    public static class DesyncFeature
    {
        public static void Register(UpdateSystem updateSystem)
        {
            updateSystem.UpdateAfter<DesyncSystem, HostAuthoritySystem>(SystemUpdatePhase.PreSimulation);
            updateSystem.UpdateAfter<CityRepairSystem, DesyncSystem>(SystemUpdatePhase.PreSimulation);
            updateSystem.UpdateAt<DesyncUISystem>(SystemUpdatePhase.UIUpdate);
        }
    }
}
