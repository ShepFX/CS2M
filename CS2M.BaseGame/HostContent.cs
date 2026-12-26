using System.Collections.Generic;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     What the host's game can build, so a joiner isn't offered anything else: items from a DLC, region pack or
    ///     asset mod the host doesn't have would exist only on the joiner's side.
    ///     The host sends a hash of the name of every item that has a place in the build menus when someone joins.
    ///     The joiner keeps it until the session ends; nothing in the game's own data is changed.
    /// </summary>
    public static class HostContent
    {
        private static HashSet<int> _items;

        /// <summary>
        ///     Goes up whenever the list changes, so the build menus know when to rebuild.
        /// </summary>
        public static int Version { get; private set; }

        /// <summary>
        ///     Host: the hashes of everything this game has in its build menus.
        /// </summary>
        public static int[] Collect()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            PrefabSystem prefabs = world?.GetExistingSystemManaged<PrefabSystem>();
            if (prefabs == null)
            {
                return null;
            }

            var hashes = new List<int>();
            using (EntityQuery query = world.EntityManager.CreateEntityQuery(new EntityQueryDesc
                   {
                       All = new[] { ComponentType.ReadOnly<PrefabData>() },
                       Any = new[] { ComponentType.ReadOnly<UIObjectData>(), ComponentType.ReadOnly<ServiceUpgradeData>() }
                   }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    string name = PrefabLookup.Name(prefabs, entity);
                    if (name != null)
                    {
                        hashes.Add(Hash(name));
                    }
                }
            }

            return hashes.ToArray();
        }

        /// <summary>
        ///     Joiner: the host's list, for this session.
        /// </summary>
        public static void Set(int[] hashes)
        {
            // an empty list would hide everything, so it counts as not knowing
            _items = hashes == null || hashes.Length == 0 ? null : new HashSet<int>(hashes);
            Version++;
        }

        /// <summary>
        ///     The session ended: everything is available again.
        /// </summary>
        public static void Clear()
        {
            if (_items != null)
            {
                _items = null;
                Version++;
            }
        }

        /// <summary>
        ///     Joiner: whether this prefab is a build menu item the host doesn't have.
        /// </summary>
        public static bool IsMissing(Entity prefab)
        {
            if (_items == null || prefab == Entity.Null)
            {
                return false;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            PrefabSystem prefabs = world?.GetExistingSystemManaged<PrefabSystem>();
            if (prefabs == null || !world.EntityManager.HasComponent<PrefabData>(prefab) ||
                !(world.EntityManager.HasComponent<UIObjectData>(prefab) ||
                  world.EntityManager.HasComponent<ServiceUpgradeData>(prefab)))
            {
                return false;
            }

            string name = PrefabLookup.Name(prefabs, prefab);
            return name != null && !_items.Contains(Hash(name));
        }

        /// <summary>
        ///     FNV-1a. string.GetHashCode isn't the same on every PC.
        /// </summary>
        public static int Hash(string name)
        {
            unchecked
            {
                uint hash = 2166136261;
                foreach (char c in name)
                {
                    hash = (hash ^ (byte)c) * 16777619;
                    hash = (hash ^ (byte)(c >> 8)) * 16777619;
                }

                return (int)hash;
            }
        }
    }
}
