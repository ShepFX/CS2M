using System.Collections.Generic;
using System.Linq;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Input;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AreaDataCmd = CS2M.BaseGame.Commands.AreaData;
using AreaNode = Game.Areas.Node;
using Edge = Game.Net.Edge;
using NetNode = Game.Net.Node;
using Transform = Game.Objects.Transform;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     PreTool phase: counts the presses of the tools' buttons, so that everything one drag does (bulldozing along
    ///     a street, painting zones or trees) is undone together.
    /// </summary>
    public partial class UndoStrokeSystem : GameSystemBase
    {
        public static int Stroke { get; private set; }

        private ProxyAction _apply;
        private ProxyAction _secondary;

        protected override void OnCreate()
        {
            base.OnCreate();
            _apply = InputManager.instance.FindAction(InputManager.kToolMap, "Apply");
            _secondary = InputManager.instance.FindAction(InputManager.kToolMap, "Secondary Apply");
        }

        protected override void OnUpdate()
        {
            UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
            if ((mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame)) ||
                (_apply != null && _apply.WasPressedThisFrame()) || (_secondary != null && _secondary.WasPressedThisFrame()))
            {
                Stroke++;
            }
        }
    }

    /// <summary>
    ///     ApplyTool phase, before the game's apply systems: notes for the undo history what this player's tool is
    ///     about to remove or change, as it still is now. UndoCaptureSystem adds the result.
    /// </summary>
    public partial class UndoMarkerSystem : GameSystemBase
    {
        private const TempFlags NotInPlace = TempFlags.Delete | TempFlags.Replace | TempFlags.Combine | TempFlags.Cancel;

        /// <summary>The action being applied this frame, or null.</summary>
        internal static UndoAction Current;

        /// <summary>The network tool applied, whose segments may belong to a building.</summary>
        internal static bool ByNetTool;

        internal static readonly Dictionary<Entity, DefinitionData[]> Objects = new Dictionary<Entity, DefinitionData[]>();
        internal static readonly HashSet<Entity> RemovedAreas = new HashSet<Entity>();
        internal static readonly Dictionary<Entity, AreaDataCmd> Areas = new Dictionary<Entity, AreaDataCmd>();
        internal static readonly Dictionary<Entity, EdgeUpgradeData> Edges = new Dictionary<Entity, EdgeUpgradeData>();
        internal static readonly Dictionary<Entity, NodeUpgradeData> Nodes = new Dictionary<Entity, NodeUpgradeData>();

        private ToolSystem _toolSystem;
        private PrefabSystem _prefabSystem;
        private ZoneSystem _zoneSystem;
        private EntityQuery _temps;

        protected override void OnCreate()
        {
            base.OnCreate();
            _toolSystem = World.GetOrCreateSystemManaged<ToolSystem>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _zoneSystem = World.GetOrCreateSystemManaged<ZoneSystem>();
            _temps = GetEntityQuery(ComponentType.ReadOnly<Temp>());
        }

        internal static void Clear()
        {
            Current = null;
            Objects.Clear();
            RemovedAreas.Clear();
            Areas.Clear();
            Edges.Clear();
            Nodes.Clear();
        }

        protected override void OnUpdate()
        {
            Clear();
            if (Command.CurrentRole == MultiplayerRole.None || !KindOf(PlaceCaptureSystem.ApplyingTool(_toolSystem), out UndoKind kind))
            {
                return;
            }

            try
            {
                Mark(kind);
            }
            catch (System.Exception e)
            {
                // never in the way of the tool itself
                Clear();
                Inbound.Failed(nameof(UndoMarkerSystem), e);
            }
        }

        private static bool KindOf(ToolBaseSystem tool, out UndoKind kind)
        {
            ByNetTool = tool is NetToolSystem;
            switch (tool)
            {
                case NetToolSystem _:
                    kind = UndoKind.Road;
                    return true;
                case ObjectToolSystem _:
                    kind = UndoKind.Placement;
                    return true;
                case BulldozeToolSystem _:
                    kind = UndoKind.Bulldoze;
                    return true;
                case ZoneToolSystem _:
                    kind = UndoKind.Zoning;
                    return true;
                case AreaToolSystem _:
                    kind = UndoKind.Area;
                    return true;
                case UpgradeToolSystem _:
                    kind = UndoKind.Rebuild;
                    return true;
                case RouteToolSystem _:
                    kind = UndoKind.Line;
                    return true;
                case TerrainToolSystem _:
                    kind = UndoKind.Terrain;
                    return true;
                case WaterToolSystem _:
                    kind = UndoKind.Water;
                    return true;
                default:
                    kind = default;
                    return false;
            }
        }

        private void Mark(UndoKind kind)
        {
            // whatever comes with this action belongs to it, not to the one before
            World.GetOrCreateSystemManaged<UndoSystem>().Settle();
            Current = new UndoAction
            {
                Kind = kind, Stroke = UndoStrokeSystem.Stroke, Time = UnityEngine.Time.realtimeSinceStartup,
                Cost = ChargeCaptureSystem.Cost(EntityManager, _temps),
                Impossible = kind >= UndoKind.Move
            };
            if (Current.Impossible)
            {
                return;
            }

            var capture = World.GetOrCreateSystemManaged<UndoCaptureSystem>();
            using (NativeArray<Entity> entities = _temps.ToEntityArray(Allocator.Temp))
            using (NativeArray<Temp> temps = _temps.ToComponentDataArray<Temp>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity original = temps[i].m_Original;
                    if (original == Entity.Null || (temps[i].m_Flags & TempFlags.Cancel) != 0 || !EntityManager.Exists(original) ||
                        EntityManager.HasComponent<Temp>(original))
                    {
                        continue;
                    }

                    if (EntityManager.HasBuffer<Cell>(original))
                    {
                        MarkZones(entities[i], original, temps[i]);
                    }
                    else if (!EntityManager.HasComponent<PrefabRef>(original))
                    {
                    }
                    else if (EntityManager.HasComponent<Area>(original))
                    {
                        MarkArea(original, temps[i]);
                    }
                    else if (EntityManager.HasComponent<Static>(original))
                    {
                        MarkObject(capture, entities[i], original, temps[i]);
                    }
                    else if ((temps[i].m_Flags & NotInPlace) == 0 && !EntityManager.HasComponent<Owner>(original))
                    {
                        MarkNet(original);
                    }
                }
            }
        }

        private void MarkObject(UndoCaptureSystem capture, Entity preview, Entity original, Temp temp)
        {
            bool owned = EntityManager.HasComponent<Owner>(original);
            if ((temp.m_Flags & TempFlags.Delete) != 0)
            {
                // a building's parts come back with the building; an upgrade taken off it doesn't come back
                if (!owned || EntityManager.HasComponent<Game.Buildings.ServiceUpgrade>(original))
                {
                    Objects[original] = owned ? null : capture.DescribeObject(original);
                }

                return;
            }

            if (owned || Current.Kind != UndoKind.Placement || !EntityManager.HasComponent<Transform>(original) || !EntityManager.HasComponent<Transform>(preview))
            {
                return;
            }

            Transform before = EntityManager.GetComponentData<Transform>(original), after = EntityManager.GetComponentData<Transform>(preview);
            bool moved = math.distancesq(before.m_Position.xz, after.m_Position.xz) > 0.01f ||
                         math.abs(math.dot(before.m_Rotation.value, after.m_Rotation.value)) < 0.9999f;
            bool rebuilt = EntityManager.HasComponent<PrefabRef>(preview) &&
                           EntityManager.GetComponentData<PrefabRef>(preview).m_Prefab != EntityManager.GetComponentData<PrefabRef>(original).m_Prefab;
            if (moved || rebuilt)
            {
                Current.Kind = moved ? UndoKind.Move : UndoKind.Rebuild;
                Current.Impossible = true;
            }
        }

        private void MarkNet(Entity original)
        {
            var upgrades = World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>();
            if (EntityManager.HasComponent<Edge>(original))
            {
                EdgeUpgradeData before = upgrades.DescribeEdge(original, null);
                if (before != null)
                {
                    Edges[original] = before;
                }
            }
            else if (EntityManager.HasComponent<NetNode>(original))
            {
                NodeUpgradeData before = upgrades.DescribeNode(original, null);
                if (before != null)
                {
                    Nodes[original] = before;
                }
            }
        }

        private void MarkArea(Entity original, Temp temp)
        {
            if (!EntityManager.HasBuffer<AreaNode>(original) || EntityManager.HasComponent<MapTile>(original))
            {
                return;
            }

            // areas owned by another area are generated from it
            Entity owner = EntityManager.HasComponent<Owner>(original) ? EntityManager.GetComponentData<Owner>(original).m_Owner : Entity.Null;
            if (owner != Entity.Null && (!EntityManager.Exists(owner) || EntityManager.HasComponent<Area>(owner)))
            {
                return;
            }

            AreaDataCmd before = World.GetOrCreateSystemManaged<AreaCaptureSystem>().Describe(original, owner);
            if ((temp.m_Flags & TempFlags.Delete) != 0)
            {
                RemovedAreas.Add(original);
                if (UndoSurroundings.HasPolicies(EntityManager, original))
                {
                    before = null;
                }
            }

            Areas[original] = before;
        }

        private void MarkZones(Entity preview, Entity original, Temp temp)
        {
            if ((temp.m_Flags & TempFlags.Delete) != 0 || !EntityManager.HasBuffer<Cell>(preview) || !EntityManager.HasComponent<Block>(original))
            {
                return;
            }

            DynamicBuffer<Cell> after = EntityManager.GetBuffer<Cell>(preview, true), before = EntityManager.GetBuffer<Cell>(original, true);
            Block block = EntityManager.GetComponentData<Block>(original);
            UndoZoneBlock changed = null;
            for (int i = 0; i < after.Length && i < before.Length; i++)
            {
                if ((after[i].m_State & CellFlags.Selected) == 0 || (before[i].m_State & CellFlags.Overridden) != 0 ||
                    before[i].m_Zone.Equals(after[i].m_Zone))
                {
                    continue;
                }

                string from = ZoneLookup.Name(before[i].m_Zone, _zoneSystem, _prefabSystem);
                string to = ZoneLookup.Name(after[i].m_Zone, _zoneSystem, _prefabSystem);
                if (from == null || to == null)
                {
                    continue;
                }

                changed ??= new UndoZoneBlock
                {
                    Block = new ZoneCellsCommand
                    {
                        PosX = block.m_Position.x, PosY = block.m_Position.y, PosZ = block.m_Position.z,
                        DirX = block.m_Direction.x, DirY = block.m_Direction.y, SizeX = block.m_Size.x, SizeY = block.m_Size.y
                    }
                };
                changed.Cells[i] = new UndoChange<string> { Before = from, After = to };
            }

            if (changed != null)
            {
                Current.Zones[UndoKeys.Block(changed.Block)] = changed;
            }
        }
    }

    /// <summary>
    ///     Runs right after the ToolOutputBarrier, when what the tool applied exists with Created, Updated and Deleted
    ///     tags, and puts this player's action in the undo history. Runs before NetDiffCaptureSystem, which forgets
    ///     what was removed for other players.
    /// </summary>
    public partial class UndoCaptureSystem : GameSystemBase
    {
        private PrefabSystem _prefabSystem;
        private EntityQuery _createdEdges;
        private EntityQuery _removedEdges;
        private EntityQuery _createdObjects;
        private EntityQuery _createdAreas;

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _createdEdges = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<Created>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _removedEdges = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<Deleted>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Created>() }
            });
            // Applied: only what a tool made
            _createdObjects = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Static>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Applied>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _createdAreas = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Area>(), ComponentType.ReadOnly<AreaNode>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Applied>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<MapTile>() }
            });
        }

        protected override void OnUpdate()
        {
            UndoAction action = UndoMarkerSystem.Current;
            if (action == null)
            {
                return;
            }

            try
            {
                if (!action.Impossible)
                {
                    Capture(action);
                }

                World.GetOrCreateSystemManaged<UndoSystem>().Add(action);
            }
            catch (System.Exception e)
            {
                Inbound.Failed(nameof(UndoCaptureSystem), e);
            }
            finally
            {
                UndoMarkerSystem.Clear();
            }
        }

        private void Capture(UndoAction action)
        {
            CaptureObjects(action);
            CaptureEdges(action);
            CaptureUpgrades(action);
            CaptureAreas(action);
            if (action.Size > UndoHistory.MaxSize)
            {
                action.Impossible = true;
                return;
            }

            if (action.Kind == UndoKind.Area && action.CreatedObjects.Count > 0)
            {
                // a building with a drawn lot, finished with the area tool
                action.Kind = UndoKind.Placement;
            }
            else if (action.Kind == UndoKind.Road && action.CreatedEdges.Count + action.RemovedEdges.Count == 0)
            {
                action.Kind = UndoKind.RoadUpgrade;
            }

            var surroundings = new UndoSurroundings(EntityManager, _prefabSystem);
            foreach (KeyValuePair<string, EdgeData> removed in action.RemovedEdges)
            {
                action.Overlapping[removed.Key] = new HashSet<string>(surroundings.Overlapping(removed.Value).Keys);
            }

            foreach (KeyValuePair<string, DefinitionData[]> removed in action.RemovedObjects)
            {
                action.Overlapping[removed.Key] = new HashSet<string>(surroundings.Overlapping(removed.Value[0]).Keys);
            }
        }

        private Entity OwnerOf(Entity entity) =>
            EntityManager.HasComponent<Owner>(entity) ? EntityManager.GetComponentData<Owner>(entity).m_Owner : Entity.Null;

        private void CaptureObjects(UndoAction action)
        {
            foreach (KeyValuePair<Entity, DefinitionData[]> marked in UndoMarkerSystem.Objects)
            {
                Entity entity = marked.Key;
                Entity owner = OwnerOf(entity);
                if (!EntityManager.Exists(entity) || !EntityManager.HasComponent<Deleted>(entity) ||
                    (owner != Entity.Null && UndoMarkerSystem.Objects.ContainsKey(owner)))
                {
                    continue;
                }

                AddRemoved(action, marked.Value);
            }

            using (NativeArray<Entity> entities = _createdObjects.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    Entity owner = OwnerOf(entity);
                    if (owner != Entity.Null && (!EntityManager.HasComponent<Game.Buildings.ServiceUpgrade>(entity) ||
                                                 !EntityManager.Exists(owner) || EntityManager.HasComponent<Created>(owner)))
                    {
                        continue;
                    }

                    NetRef created = NetRefs.Describe(EntityManager, entity, _prefabSystem);
                    if (created.Kind == 3 && created.Prefab != null)
                    {
                        action.CreatedObjects[UndoKeys.Object(created.Prefab, created.A)] = created;
                    }
                }
            }
        }

        private static void AddRemoved(UndoAction action, DefinitionData[] definitions)
        {
            if (definitions == null)
            {
                action.Impossible = true;
                return;
            }

            action.RemovedObjects[UndoKeys.Object(definitions[0].Prefab, definitions[0].Object.Position)] = definitions;
        }

        private void CaptureEdges(UndoAction action)
        {
            var netDiff = World.GetOrCreateSystemManaged<NetDiffCaptureSystem>();
            var upgrades = World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>();
            using (NativeArray<Entity> entities = _createdEdges.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    EdgeData edge = IsOwnWork(entity) ? netDiff.DescribeEdge(entity) : null;
                    if (edge != null)
                    {
                        action.CreatedEdges[UndoKeys.Edge(edge)] = edge;
                    }
                }
            }

            var blocks = new HashSet<Entity>();
            using (NativeArray<Entity> entities = _removedEdges.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (NetDiffCaptureSystem.Received.Contains(entity) || !IsOwnWork(entity))
                    {
                        continue;
                    }

                    EdgeData edge = netDiff.DescribeEdge(entity);
                    if (edge == null)
                    {
                        action.Impossible = true;
                        continue;
                    }

                    string key = UndoKeys.Edge(edge);
                    action.RemovedEdges[key] = edge;
                    action.RemovedZoning[key] = netDiff.DescribeZoning(entity, blocks).ToArray();
                    if (EntityManager.HasComponent<Upgraded>(entity) || EntityManager.HasBuffer<SubReplacement>(entity))
                    {
                        action.RemovedUpgrades[key] = upgrades.DescribeEdge(entity, null);
                    }
                }
            }
        }

        // the segments of a building come and go with it; only the network tool changes one by itself
        private bool IsOwnWork(Entity edge)
        {
            Entity owner = OwnerOf(edge);
            return owner == Entity.Null || (UndoMarkerSystem.ByNetTool && EntityManager.Exists(owner) &&
                                            EntityManager.HasComponent<Transform>(owner) && !EntityManager.HasComponent<Deleted>(owner));
        }

        private void CaptureUpgrades(UndoAction action)
        {
            var upgrades = World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>();
            foreach (KeyValuePair<Entity, EdgeUpgradeData> marked in UndoMarkerSystem.Edges)
            {
                EdgeUpgradeData after = IsThere(marked.Key) ? upgrades.DescribeEdge(marked.Key, null) : null;
                if (after != null && UndoKeys.State(after) != UndoKeys.State(marked.Value))
                {
                    string key = UndoKeys.Edge("", after.Curve);
                    marked.Value.Edge = after.Edge;
                    action.EdgeUpgrades[key] = new UndoChange<EdgeUpgradeData> { Before = marked.Value, After = after };
                }
            }

            foreach (KeyValuePair<Entity, NodeUpgradeData> marked in UndoMarkerSystem.Nodes)
            {
                NodeUpgradeData after = IsThere(marked.Key) ? upgrades.DescribeNode(marked.Key, null) : null;
                if (after != null && UndoKeys.State(after) != UndoKeys.State(marked.Value))
                {
                    marked.Value.Node = after.Node;
                    action.NodeUpgrades[UndoKeys.Object("", after.Node.A)] = new UndoChange<NodeUpgradeData> { Before = marked.Value, After = after };
                }
            }
        }

        private bool IsThere(Entity entity) => EntityManager.Exists(entity) && !EntityManager.HasComponent<Deleted>(entity);

        private void CaptureAreas(UndoAction action)
        {
            var capture = World.GetOrCreateSystemManaged<AreaCaptureSystem>();
            foreach (KeyValuePair<Entity, AreaDataCmd> marked in UndoMarkerSystem.Areas)
            {
                Entity entity = marked.Key;
                Entity owner = OwnerOf(entity);
                if (!EntityManager.Exists(entity) || AreaApplySystem.Received.Contains(entity) ||
                    (owner != Entity.Null && action.Kind != UndoKind.Area && action.Kind != UndoKind.Bulldoze))
                {
                    // an upgrade or a road can make a building's areas anew
                    continue;
                }

                if (EntityManager.HasComponent<Deleted>(entity))
                {
                    // removed with its building, which brings it back
                    if (!UndoMarkerSystem.RemovedAreas.Contains(entity) || (owner != Entity.Null && !IsThere(owner)))
                    {
                        continue;
                    }

                    if (marked.Value == null)
                    {
                        action.Impossible = true;
                        continue;
                    }

                    action.RemovedAreas[UndoKeys.Area(marked.Value)] = marked.Value;
                    continue;
                }

                if (action.Kind != UndoKind.Area)
                {
                    continue;
                }

                AreaDataCmd after = capture.Describe(entity, owner);
                if (after == null || marked.Value == null)
                {
                    action.Impossible |= after != marked.Value;
                }
                else if (UndoKeys.Area(after) != UndoKeys.Area(marked.Value))
                {
                    action.ReshapedAreas[UndoKeys.Area(after)] = new UndoChange<AreaDataCmd> { Before = marked.Value, After = after };
                }
            }

            if (action.Kind != UndoKind.Area)
            {
                return;
            }

            using (NativeArray<Entity> entities = _createdAreas.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    // the lot of a building made in the same go, or generated from another area
                    Entity owner = OwnerOf(entity);
                    if (owner != Entity.Null && (!IsThere(owner) || EntityManager.HasComponent<Created>(owner) || EntityManager.HasComponent<Area>(owner)))
                    {
                        continue;
                    }

                    AreaDataCmd area = capture.Describe(entity, owner);
                    if (area != null)
                    {
                        action.CreatedAreas[UndoKeys.Area(area)] = area;
                    }
                }
            }
        }

        /// <summary>
        ///     Everything needed to build this object again, or null when it had something that can't be put back:
        ///     upgrades, a place on another object or a road, damage.
        /// </summary>
        internal DefinitionData[] DescribeObject(Entity entity)
        {
            if (!EntityManager.HasComponent<Transform>(entity) || EntityManager.HasComponent<Destroyed>(entity) ||
                EntityManager.HasComponent<Abandoned>(entity) || EntityManager.HasComponent<Attachment>(entity) ||
                (EntityManager.HasComponent<Attached>(entity) && EntityManager.GetComponentData<Attached>(entity).m_Parent != Entity.Null) ||
                (EntityManager.HasBuffer<InstalledUpgrade>(entity) && EntityManager.GetBuffer<InstalledUpgrade>(entity, true).Length > 0))
            {
                return null;
            }

            var describe = World.GetOrCreateSystemManaged<LotBuildingCaptureSystem>();
            if (EntityManager.HasComponent<Building>(entity))
            {
                List<DefinitionData> definitions = describe.Describe(entity);
                return definitions != null && definitions.Count <= Inbound.MaxDefinitionsPerCommand ? definitions.ToArray() : null;
            }

            DefinitionData single = describe.DescribeObject(entity, out _, out _);
            if (single != null && EntityManager.HasComponent<Tree>(entity))
            {
                Tree tree = EntityManager.GetComponentData<Tree>(entity);
                single.Object.Age = UndoTree.Age((int)tree.m_State, tree.m_Growth);
            }

            return single != null ? new[] { single } : null;
        }

        /// <summary>
        ///     Removed with the delete button in an info panel, at the start of Modification1, so everything that
        ///     belongs to it is still there.
        /// </summary>
        internal void AddPanelDelete(List<Entity> removed)
        {
            try
            {
                var action = new UndoAction
                {
                    // each one by itself, never a part of what a tool did
                    Kind = UndoKind.Bulldoze, Stroke = -1 - UnityEngine.Time.frameCount, Time = UnityEngine.Time.realtimeSinceStartup
                };
                foreach (Entity entity in removed)
                {
                    if (!removed.Contains(OwnerOf(entity)))
                    {
                        AddRemoved(action, EntityManager.HasComponent<Owner>(entity) ? null : DescribeObject(entity));
                    }
                }

                var surroundings = new UndoSurroundings(EntityManager, _prefabSystem);
                foreach (KeyValuePair<string, DefinitionData[]> pair in action.RemovedObjects)
                {
                    action.Overlapping[pair.Key] = new HashSet<string>(surroundings.Overlapping(pair.Value[0]).Keys);
                }

                UndoSystem undo = World.GetOrCreateSystemManaged<UndoSystem>();
                undo.Settle();
                undo.Add(action);
            }
            catch (System.Exception e)
            {
                Inbound.Failed(nameof(UndoCaptureSystem), e);
            }
        }
    }
}
