using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Applies zoning received from other players to the matching local block,
    ///     with the same rules as the game's ApplyZonesSystem.
    /// </summary>
    public partial class ZoneApplySystem : GameSystemBase
    {
        public static readonly InboundQueue<ZoneCellsCommand> Pending = new InboundQueue<ZoneCellsCommand>("ZoneApplySystem", 4096, 64);

        private const float IndexCellSize = 1f;

        private EntityQuery _blocks;
        private PrefabSystem _prefabSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _blocks = GetEntityQuery(
                ComponentType.ReadOnly<Block>(),
                ComponentType.ReadOnly<Cell>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Deleted>());
        }

        protected override void OnUpdate()
        {
            // received while joining: wait until the city has loaded
            if (Pending.IsEmpty || Command.CurrentRole == MultiplayerRole.None)
            {
                return;
            }

            var commands = new List<ZoneCellsCommand>();
            while (Pending.TryDequeue(out ZoneCellsCommand command))
            {
                commands.Add(command);
            }

            if (commands.Count == 0)
            {
                return;
            }

            Entity[] targets = FindBlocks(commands);
            for (int i = 0; i < commands.Count; i++)
            {
                try
                {
                    Apply(targets[i], commands[i]);
                }
                catch (System.Exception e)
                {
                    Inbound.Failed(nameof(ZoneApplySystem), e);
                }
            }
        }

        private void Apply(Entity target, ZoneCellsCommand command)
        {
            if (target == Entity.Null)
            {
                Inbound.Warn("zone-block-missing", $"Zoning received for a block that doesn't exist here ({command.PosX}, {command.PosY}, {command.PosZ})");
                return;
            }

            ZoneType?[] zones = ZoneLookup.Read(command, EntityManager, _prefabSystem);
            // the handler made Cells and Zones the same length
            DynamicBuffer<Cell> cells = EntityManager.GetBuffer<Cell>(target);
            int count = System.Math.Min(command.Cells.Length, command.Zones.Length);
            for (int i = 0; i < count; i++)
            {
                int index = command.Cells[i];
                if (index < 0 || index >= cells.Length || command.Zones[i] >= zones.Length ||
                    !(zones[command.Zones[i]] is ZoneType zone))
                {
                    continue;
                }

                Cell cell = cells[index];
                if ((cell.m_State & CellFlags.Overridden) != 0)
                {
                    if (cell.m_Zone.Equals(zone))
                    {
                        cell.m_State &= ~CellFlags.Overridden;
                    }
                }
                else
                {
                    cell.m_Zone = zone;
                }

                cells[index] = cell;
            }

            if (!EntityManager.HasComponent<Updated>(target))
            {
                EntityManager.AddComponent<Updated>(target);
            }

            BaseGameLog.Info($"Zoning received: {count} cells on block at ({command.PosX}, {command.PosY}, {command.PosZ})");
        }

        private static long Key(int x, int z) => ((long)x << 32) | (uint)z;

        /// <summary>
        ///     The block of each command, or Entity.Null. The few commands are indexed by position, not the city's
        ///     blocks, so a big city costs one lookup per block and no memory.
        /// </summary>
        internal Entity[] FindBlocks(List<ZoneCellsCommand> commands)
        {
            var found = new Entity[commands.Count];
            var index = new Dictionary<long, List<int>>();
            for (int i = 0; i < commands.Count; i++)
            {
                int cx = (int)math.floor(commands[i].PosX / IndexCellSize);
                int cz = (int)math.floor(commands[i].PosZ / IndexCellSize);
                // the match distance (0.1 m) is less than a cell, so the neighbouring cells cover it
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long key = Key(cx + dx, cz + dz);
                        if (!index.TryGetValue(key, out List<int> list))
                        {
                            index[key] = list = new List<int>(1);
                        }

                        list.Add(i);
                    }
                }
            }

            using (NativeArray<Entity> entities = _blocks.ToEntityArray(Allocator.Temp))
            using (NativeArray<Block> blocks = _blocks.ToComponentDataArray<Block>(Allocator.Temp))
            {
                for (int b = 0; b < blocks.Length; b++)
                {
                    Block block = blocks[b];
                    if (!index.TryGetValue(Key((int)math.floor(block.m_Position.x / IndexCellSize),
                            (int)math.floor(block.m_Position.z / IndexCellSize)), out List<int> near))
                    {
                        continue;
                    }

                    foreach (int i in near)
                    {
                        if (found[i] == Entity.Null && Matches(block, commands[i]))
                        {
                            found[i] = entities[b];
                        }
                    }
                }
            }

            return found;
        }

        private static bool Matches(Block block, ZoneCellsCommand command) =>
            block.m_Size.x == command.SizeX && block.m_Size.y == command.SizeY &&
            math.distancesq(block.m_Position, new float3(command.PosX, command.PosY, command.PosZ)) < 0.01f &&
            math.dot(block.m_Direction, new float2(command.DirX, command.DirY)) > 0.999f;
    }
}
