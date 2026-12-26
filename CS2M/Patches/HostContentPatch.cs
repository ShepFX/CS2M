using System.Reflection;
using CS2M.BaseGame;
using Game.Prefabs;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using HarmonyLib;
using Unity.Collections;
using Unity.Entities;

namespace CS2M.Patches
{
    /// <summary>
    ///     While connected to a host: leaves out of the build menus what the host's game doesn't have
    ///     (<see cref="HostContent" />), and doesn't let it be picked any other way.
    /// </summary>
    public static class HostContentPatch
    {
        private static readonly FieldInfo ToolbarChanged = AccessTools.Field(typeof(ToolbarUISystem), "m_UniqueAssetStatusChanged");

        private static int _toolbarVersion;

        public static void Apply(Harmony harmony)
        {
            Patch(harmony, typeof(ToolbarUISystem), "FilterOutUpgrades", null, nameof(FilterAssets));
            if (ToolbarChanged?.FieldType == typeof(bool))
            {
                Patch(harmony, typeof(ToolbarUISystem), "OnUpdate", nameof(RefreshToolbar), null);
            }

            Patch(harmony, typeof(ToolSystem), nameof(ToolSystem.ActivatePrefabTool), nameof(ActivatePrefabTool), null);
            Patch(harmony, typeof(UpgradeMenuUISystem), "SelectUpgrade", nameof(SelectUpgrade), null);
        }

        private static void Patch(Harmony harmony, System.Type type, string method, string prefix, string postfix)
        {
            MethodInfo target = AccessTools.Method(type, method);
            if (target == null)
            {
                Log.Warn($"{type.Name}.{method} not found: joiners may be offered items the host doesn't have");
                return;
            }

            harmony.Patch(target,
                prefix == null ? null : new HarmonyMethod(typeof(HostContentPatch), prefix),
                postfix == null ? null : new HarmonyMethod(typeof(HostContentPatch), postfix));
        }

        /// <summary>
        ///     The last filter every toolbar list goes through, before it is sorted and shown.
        /// </summary>
        public static void FilterAssets(NativeList<UIObjectInfo> __0)
        {
            for (int i = __0.Length - 1; i >= 0; i--)
            {
                if (HostContent.IsMissing(__0[i].entity))
                {
                    __0.RemoveAtSwapBack(i);
                }
            }
        }

        public static void RefreshToolbar(ToolbarUISystem __instance)
        {
            if (_toolbarVersion != HostContent.Version)
            {
                _toolbarVersion = HostContent.Version;
                ToolbarChanged.SetValue(__instance, true);
            }
        }

        /// <summary>
        ///     Without a prefab the game goes back to its default tool, as for anything it can't place.
        /// </summary>
        public static void ActivatePrefabTool(ref PrefabBase __0)
        {
            PrefabSystem prefabs = World.DefaultGameObjectInjectionWorld?.GetExistingSystemManaged<PrefabSystem>();
            if (__0 != null && prefabs != null && prefabs.TryGetEntity(__0, out Entity entity) && HostContent.IsMissing(entity))
            {
                Tell(__0.name);
                __0 = null;
            }
        }

        /// <summary>
        ///     The upgrade list can't be shortened (it writes its length first), so picking one is refused instead.
        /// </summary>
        public static bool SelectUpgrade(Entity __0, Entity __1)
        {
            if (!HostContent.IsMissing(__0) && !HostContent.IsMissing(__1))
            {
                return true;
            }

            Tell("This upgrade");
            return false;
        }

        private static void Tell(string item)
        {
            CS2M.API.Chat.Instance?.PrintGameMessage($"{item} can't be built here: the host's game doesn't have it.");
        }
    }
}
