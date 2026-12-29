using System.Collections.Generic;
using CS2M.BaseGame.Commands;
using Game.Prefabs;
using Game.Zones;
using Unity.Entities;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     The game numbers zones in the order it loads them, so the same number can be a different zone in a game
    ///     with other DLCs. Zones are therefore sent by prefab name, each name once per command.
    /// </summary>
    internal static class ZoneLookup
    {
        private const string Unzoned = "";

        /// <summary>
        ///     The zone's prefab name, empty for unzoned; null if it has none.
        /// </summary>
        public static string Name(ZoneType zone, ZoneSystem zoneSystem, PrefabSystem prefabSystem) =>
            zone.m_Index == 0 ? Unzoned : PrefabLookup.Name(prefabSystem, zoneSystem.GetPrefab(zone));

        /// <summary>
        ///     Puts the cells and their zones on the command. Cells whose zone has no prefab are left out.
        /// </summary>
        public static void Write(ZoneCellsCommand command, List<int> cells, List<ushort> zones, ZoneSystem zoneSystem,
            PrefabSystem prefabSystem)
        {
            var sentCells = new List<int>(cells.Count);
            var sentZones = new List<ushort>(cells.Count);
            var names = new List<string>();
            var positions = new Dictionary<ushort, int>();
            for (int i = 0; i < cells.Count; i++)
            {
                if (!positions.TryGetValue(zones[i], out int position))
                {
                    string name = Name(new ZoneType { m_Index = zones[i] }, zoneSystem, prefabSystem);
                    position = name == null ? -1 : names.Count;
                    positions[zones[i]] = position;
                    if (name != null)
                    {
                        names.Add(name);
                    }
                }

                if (position >= 0)
                {
                    sentCells.Add(cells[i]);
                    sentZones.Add((ushort)position);
                }
            }

            command.Cells = sentCells.ToArray();
            command.Zones = sentZones.ToArray();
            command.ZoneNames = names.ToArray();
        }

        /// <summary>
        ///     This game's zone for each of the command's names; null for the ones it doesn't have.
        /// </summary>
        public static ZoneType?[] Read(ZoneCellsCommand command, EntityManager entityManager, PrefabSystem prefabSystem)
        {
            var zones = new ZoneType?[command.ZoneNames.Length];
            for (int i = 0; i < zones.Length; i++)
            {
                string name = command.ZoneNames[i];
                if (name == Unzoned)
                {
                    zones[i] = default(ZoneType);
                    continue;
                }

                Entity prefab = PrefabLookup.Find(entityManager, prefabSystem, name);
                if (prefab != Entity.Null && entityManager.HasComponent<ZoneData>(prefab))
                {
                    zones[i] = entityManager.GetComponentData<ZoneData>(prefab).m_ZoneType;
                }
                else
                {
                    Inbound.Warn("zone-missing", $"Zoning received for a zone this game doesn't have: {name}");
                }
            }

            return zones;
        }
    }
}
