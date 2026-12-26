using CS2M.BaseGame.Systems;
using Game;
using Game.Events;
using Game.Objects;
using Game.Tools;

namespace CS2M.BaseGame.Features
{
    /// <summary>
    ///     Fires, storms, floods and what they destroy: the same for everyone, as on the host.
    /// </summary>
    public static class HazardsFeature
    {
        public static void Register(UpdateSystem updateSystem)
        {
            updateSystem.UpdateBefore<DisasterSyncSystem, GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<HazardSyncSystem, GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            // after Game.Events.InitializeSystem, which sends the first messages of a new event
            updateSystem.UpdateBefore<HazardGateSystem, DamageSystem>(SystemUpdatePhase.Modification2);
            updateSystem.UpdateBefore<HazardGateSystem, IgniteSystem>(SystemUpdatePhase.Modification4);
            updateSystem.UpdateBefore<RebuildCaptureSystem, ApplyObjectsSystem>(SystemUpdatePhase.ApplyTool);
        }
    }
}
