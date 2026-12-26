using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CS2M.BaseGame;
using Game.Routes;
using Game.Simulation;
using Game.UI.InGame;
using HarmonyLib;
using Unity.Entities;

namespace CS2M.Patches
{
    /// <summary>
    ///     Joiners: stops the panel buttons whose effect can't be put back once it happened (the delete buttons and
    ///     the development tree) when the host doesn't allow them (<see cref="Permissions" />). Everything else is
    ///     stopped by ToolGuardSystem or put back by the sync systems.
    /// </summary>
    public static class PermissionPatch
    {
        public static void Apply(Harmony harmony)
        {
            Patch(harmony, typeof(DevTreeSystem), nameof(DevTreeSystem.Purchase), nameof(Purchase));
            Patch(harmony, typeof(ActionsSection), "OnDelete", nameof(Delete));
            Patch(harmony, typeof(UpgradesSection), "OnDelete", nameof(Delete));
            Patch(harmony, typeof(TransportationOverviewUISystem), "DeleteLine", nameof(Delete));
        }

        private static void Patch(Harmony harmony, Type type, string method, string prefix)
        {
            List<MethodInfo> targets = AccessTools.GetDeclaredMethods(type).Where(m => m.Name == method).ToList();
            if (targets.Count == 0)
            {
                Log.Warn($"{type.Name}.{method} not found: a joiner's game won't stop this when the host doesn't allow it");
            }

            foreach (MethodInfo target in targets)
            {
                harmony.Patch(target, new HarmonyMethod(typeof(PermissionPatch), prefix));
            }
        }

        public static bool Purchase() => !Permissions.Block(Permission.Manage);

        public static bool Delete(object[] __args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            Entity entity = __args.OfType<Entity>().DefaultIfEmpty(
                world.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity ?? Entity.Null).First();
            // removing a line is part of making lines, as for the host (Permissions.Needed)
            return !Permissions.Block(world.EntityManager.HasComponent<Route>(entity)
                ? Permission.Build | Permission.Bulldoze
                : Permission.Bulldoze);
        }
    }
}
