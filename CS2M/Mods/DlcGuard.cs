using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Colossal.PSI.Common;
using CS2M.API.Commands;
using CS2M.BaseGame;
using Game.Prefabs;
using Unity.Entities;

namespace CS2M.Mods
{
    /// <summary>
    ///     Host: a player may join with DLCs the host doesn't have. What they place from those can't be built here,
    ///     so it is refused before it is applied or passed on.
    /// </summary>
    public static class DlcGuard
    {
        /// <summary>
        ///     The first prefab in the command that this game doesn't have, or that belongs to one of the sender's
        ///     extra DLCs. Null when there is none.
        /// </summary>
        public static string FindRefused(CommandBase command, ICollection<int> extraDlcs)
        {
            if (extraDlcs.Count == 0)
            {
                return null;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            PrefabSystem prefabs = world?.GetExistingSystemManaged<PrefabSystem>();
            if (prefabs == null)
            {
                return null;
            }

            foreach (string name in NewContent.PrefabNames(command))
            {
                if (!PrefabLookup.TryFindPrefab(world.EntityManager, prefabs, name, out PrefabBase prefab) ||
                    (RequiredDlc(prefab) is int dlc && extraDlcs.Contains(dlc)))
                {
                    return name;
                }
            }

            return null;
        }

        /// <summary>
        ///     The DLC a prefab says it needs, or null: prefab -> ContentPrerequisite -> content prefab -> its DLC id.
        ///     Read through reflection, so a game update that changes this only weakens the guard.
        /// </summary>
        private static int? RequiredDlc(object prefab)
        {
            object prerequisite = Component(prefab, component => component.GetType().Name == "ContentPrerequisite");
            object content = prerequisite == null ? null : FieldOfType<PrefabBase>(prerequisite, "m_ContentPrerequisite");
            object requirement = content == null ? null : Component(content, component => FieldOfType<DlcId>(component, "m_Dlc") != null);
            return requirement == null ? (int?)null : ((DlcId)FieldOfType<DlcId>(requirement, "m_Dlc")).id;
        }

        private static object Component(object prefab, Func<object, bool> match)
        {
            if (prefab.GetType().GetField("components")?.GetValue(prefab) is IEnumerable components)
            {
                foreach (object component in components)
                {
                    if (component != null && match(component))
                    {
                        return component;
                    }
                }
            }

            return null;
        }

        private static object FieldOfType<T>(object owner, string name)
        {
            FieldInfo field = owner.GetType().GetField(name);
            return field != null && typeof(T).IsAssignableFrom(field.FieldType) ? field.GetValue(owner) : null;
        }
    }
}
