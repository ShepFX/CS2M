using System.Collections.Generic;
using System.Linq;
using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game.Areas;
using Game.Common;
using Game.Input;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Game.UI;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AreaDataCmd = CS2M.BaseGame.Commands.AreaData;
using AreaNode = Game.Areas.Node;
using Edge = Game.Net.Edge;
using NetNode = Game.Net.Node;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Undoes this player's own last action, with a key or the button in the HUD. An undo is ordinary work of this
    ///     player in the other direction: it is made of the commands for building and bulldozing, applied here by the
    ///     systems that apply other players' work and sent to everyone, so the host checks it like anything else.
    ///     It is all or nothing: when someone has changed, used or built on what the action made, or something new
    ///     stands where it removed something, nothing happens and the player is told. Only zoning is undone in part,
    ///     where nothing has been built on it yet.
    /// </summary>
    public partial class UndoSystem : UISystemBase
    {
        /// <summary>The undo key, registered with the mod's settings.</summary>
        public static ProxyAction Key;

        // when the game has made the zone blocks along a new road and connected the buildings to it
        private const float SettleTime = 1.5f;

        // an undone action has to be finished before the one before it can be compared with the city
        private const float Pause = 1f;

        // upgrades and zoning of a segment that is being put back wait until the game has made it, and its zone blocks
        private const float UpgradeDelay = 0.5f;
        private const float ZoningDelay = 2f;
        private const float NoticeTime = 5f;
        private const int ObjectsPerCommand = 200;
        private const int StepsAtOnce = 100;
        private const float StepsPerSecond = 100f;

        private readonly UndoHistory _history = new UndoHistory();
        private readonly List<Step> _later = new List<Step>();
        private float _readyAt;
        private float _noticeUntil;
        private PrefabSystem _prefabSystem;
        private UndoSurroundings _surroundings;

        // the UndoKind of what an undo would undo, "Busy" for a moment after one, or empty
        private ValueBinding<string> _next;

        // "<result>:<UndoKind>" for a few seconds after an undo: Done, Partly, Changed, Blocked, Impossible or Nothing
        private ValueBinding<string> _notice;

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _surroundings = new UndoSurroundings(EntityManager, _prefabSystem);
            AddBinding(_next = new ValueBinding<string>("CS2M", "UndoNext", ""));
            AddBinding(_notice = new ValueBinding<string>("CS2M", "UndoNotice", ""));
            AddBinding(new TriggerBinding("CS2M", "Undo", Undo));
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            Forget();
        }

        private void Forget()
        {
            _history.Clear();
            _later.Clear();
            _readyAt = 0f;
        }

        protected override void OnUpdate()
        {
            bool playing = Command.CurrentRole != MultiplayerRole.None;
            if (Key != null && Key.shouldBeEnabled != playing)
            {
                Key.shouldBeEnabled = playing;
            }

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!playing)
            {
                Forget();
            }
            else
            {
                foreach (Step step in _later.Where(step => now >= step.At).ToList())
                {
                    _later.Remove(step);
                    step.Do();
                }

                if (_history.Last != null && now - _history.Last.Time > SettleTime)
                {
                    Settle();
                }

                // not while typing in the chat
                if (Key != null && Key.WasPressedThisFrame() && !Presence.InMenu && !InputManager.instance.hasInputFieldFocus)
                {
                    Undo();
                }
            }

            string next = _history.Last == null ? "" : now < _readyAt ? "Busy" : _history.Last.Kind.ToString();
            if (next != _next.value)
            {
                _next.Update(next);
            }

            if (_notice.value.Length > 0 && (now > _noticeUntil || !playing))
            {
                _notice.Update("");
            }
        }

        internal void Add(UndoAction action) => _history.Add(action);

        /// <summary>
        ///     Remembers what belongs to the things the last action made, to recognise later what was added.
        /// </summary>
        internal void Settle()
        {
            UndoAction action = _history.Last;
            if (action == null || action.Settled)
            {
                return;
            }

            action.Settled = true;
            if (action.Impossible)
            {
                return;
            }

            foreach (KeyValuePair<string, EdgeData> created in action.CreatedEdges)
            {
                if (Find(created.Value, out Entity edge))
                {
                    action.Around[created.Key] = _surroundings.OfEdge(edge, World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>());
                }
            }

            foreach (KeyValuePair<string, NetRef> created in action.CreatedObjects)
            {
                if (NetRefs.Resolve(EntityManager, created.Value, out Entity entity, _prefabSystem) && entity != Entity.Null)
                {
                    action.Around[created.Key] = _surroundings.OfObject(entity);
                }
            }
        }

        private void Notify(string result, UndoKind kind)
        {
            _notice.Update(result + ":" + kind);
            _noticeUntil = UnityEngine.Time.realtimeSinceStartup + NoticeTime;
        }

        // ---------- undoing ----------

        private enum Result { Done, Partly, Changed, Blocked, NotAllowed }

        private void Undo()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (Command.CurrentRole == MultiplayerRole.None || Command.SendToAll == null || now < _readyAt)
            {
                return;
            }

            UndoAction action = _history.Last;
            if (action == null)
            {
                Notify("Nothing", default);
                return;
            }

            if (action.Impossible)
            {
                _history.DropLast();
                Notify("Impossible", action.Kind);
                return;
            }

            Result result;
            try
            {
                result = Undo(action);
            }
            catch (System.Exception e)
            {
                Inbound.Failed(nameof(UndoSystem), e);
                result = Result.Changed;
            }

            if (result == Result.NotAllowed)
            {
                // the message about permissions is already on screen; the host may allow it later
                return;
            }

            _history.DropLast();
            if (result == Result.Done || result == Result.Partly)
            {
                _readyAt = (_later.Count > 0 ? _later.Max(step => step.At) : now) + Pause;
            }

            BaseGameLog.Info($"Undo of {action.Kind}: {result}");
            Notify(result.ToString(), action.Kind);
        }

        private Result Undo(UndoAction action)
        {
            if (!FindCreated(action, out HashSet<Entity> edges, out HashSet<Entity> objects) ||
                !UpgradesUnchanged(action) || !AreasUnchanged(action))
            {
                return Result.Changed;
            }

            var going = new HashSet<Entity>(edges.Concat(objects));
            if (!FindEmptyJunctions(action, going, edges, out List<NetRef> junctions))
            {
                return Result.Changed;
            }

            if (InTheWay(action, going))
            {
                return Result.Blocked;
            }

            List<ZoneCellsCommand> zones = Zones(action, out int kept);
            if (zones.Count == 0 && action.Zones.Count > 0 && action.Size == action.Zones.Count)
            {
                return Result.Changed;
            }

            var steps = new List<Step>();
            if (objects.Count > 0)
            {
                Plan(steps, new BulldozeCommand { Targets = action.CreatedObjects.Values.ToArray() }, BulldozeApplySystem.Pending);
            }

            if (action.CreatedEdges.Count + action.RemovedEdges.Count > 0)
            {
                Plan(steps, new NetDiffCommand
                {
                    DeletedEdges = action.CreatedEdges.Values.Select(e => new NetRef { Kind = 2, A = End(e.Curve, 0), B = End(e.Curve, 9) }).ToArray(),
                    DeletedNodes = junctions.ToArray(),
                    CreatedEdges = action.RemovedEdges.Values.ToArray()
                }, NetDiffApplySystem.Pending);
            }

            if (action.EdgeUpgrades.Count + action.NodeUpgrades.Count > 0)
            {
                Plan(steps, new RoadUpgradeCommand
                {
                    Edges = action.EdgeUpgrades.Values.Select(c => c.Before).ToArray(),
                    Nodes = action.NodeUpgrades.Values.Select(c => c.Before).ToArray()
                }, RoadUpgradeApplySystem.Pending);
            }

            // later: a segment of another type may still be in the same place
            EdgeUpgradeData[] upgraded = action.RemovedUpgrades.Values.Where(u => u != null).ToArray();
            if (upgraded.Length > 0)
            {
                Plan(steps, new RoadUpgradeCommand { Edges = upgraded }, RoadUpgradeApplySystem.Pending, UpgradeDelay);
            }

            foreach (DefinitionData[] building in action.RemovedObjects.Values.Where(d => d.Length > 1))
            {
                Plan(steps, new PlaceCommand { Definitions = building }, PlaceApplySystem.Pending);
            }

            DefinitionData[] single = action.RemovedObjects.Values.Where(d => d.Length == 1).Select(d => d[0]).ToArray();
            for (int i = 0; i < single.Length; i += ObjectsPerCommand)
            {
                Plan(steps, new PlaceCommand { Definitions = single.Skip(i).Take(ObjectsPerCommand).ToArray() }, PlaceApplySystem.Pending);
            }

            PlanAreas(steps, action);
            foreach (ZoneCellsCommand zone in zones)
            {
                Plan(steps, zone, ZoneApplySystem.Pending);
            }

            foreach (ZoneCellsCommand zoning in action.RemovedZoning.Values.SelectMany(z => z))
            {
                Plan(steps, zoning, ZoneApplySystem.Pending, ZoningDelay);
            }

            // before anything happens: an undo the host would refuse half of must not start
            foreach (Step step in steps)
            {
                if (Permissions.Block(Permissions.Needed(step.Command)))
                {
                    return Result.NotAllowed;
                }
            }

            // the host drops messages that come much faster than this (PeerState.Messages)
            for (int i = StepsAtOnce; i < steps.Count; i++)
            {
                steps[i].At += (i - StepsAtOnce) / StepsPerSecond;
            }

            float now = UnityEngine.Time.realtimeSinceStartup;
            foreach (Step step in steps)
            {
                if (step.At <= now)
                {
                    step.Do();
                }
                else
                {
                    _later.Add(step);
                }
            }

            PayBack(action.Cost);
            return kept > 0 ? Result.Partly : Result.Done;
        }

        private class Step
        {
            public CommandBase Command;
            public System.Action Do;
            public float At;
        }

        private static void Plan<T>(List<Step> steps, T command, InboundQueue<T> queue, float delay = 0f) where T : CommandBase =>
            steps.Add(new Step
            {
                Command = command, At = UnityEngine.Time.realtimeSinceStartup + delay,
                Do = () =>
                {
                    Command.SendToAll?.Invoke(command);
                    queue.Enqueue(command);
                }
            });

        private static float[] End(float[] curve, int from) => new[] { curve[from], curve[from + 1], curve[from + 2] };

        private void PayBack(long cost)
        {
            if (cost == 0)
            {
                return;
            }

            if (Command.CurrentRole == MultiplayerRole.Server)
            {
                World.GetOrCreateSystemManaged<HostAuthoritySystem>().Refund(cost);
            }
            else
            {
                Command.SendToServer?.Invoke(new ChargeCommand { Amount = (int)math.clamp(-cost, int.MinValue, int.MaxValue) });
            }
        }

        // ---------- whether it can be undone ----------

        private bool Find(EdgeData data, out Entity edge) =>
            NetRefs.Resolve(EntityManager, new NetRef { Kind = 2, A = End(data.Curve, 0), B = End(data.Curve, 9) }, out edge) &&
            edge != Entity.Null &&
            PrefabLookup.Name(_prefabSystem, EntityManager.GetComponentData<PrefabRef>(edge).m_Prefab) == data.Prefab;

        /// <summary>
        ///     The things the action made, or false when one is gone or has something on it that wasn't there.
        /// </summary>
        private bool FindCreated(UndoAction action, out HashSet<Entity> edges, out HashSet<Entity> objects)
        {
            edges = new HashSet<Entity>();
            objects = new HashSet<Entity>();
            var upgrades = World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>();
            foreach (KeyValuePair<string, EdgeData> created in action.CreatedEdges)
            {
                if (!Find(created.Value, out Entity edge) || HasMore(action, created.Key, _surroundings.OfEdge(edge, upgrades)))
                {
                    return false;
                }

                edges.Add(edge);
            }

            foreach (KeyValuePair<string, NetRef> created in action.CreatedObjects)
            {
                if (!NetRefs.Resolve(EntityManager, created.Value, out Entity entity, _prefabSystem) || entity == Entity.Null ||
                    HasMore(action, created.Key, _surroundings.OfObject(entity)))
                {
                    return false;
                }

                objects.Add(entity);
            }

            return true;
        }

        private static bool HasMore(UndoAction action, string key, HashSet<string> now) =>
            action.Around.TryGetValue(key, out HashSet<string> then) && !now.IsSubsetOf(then);

        /// <summary>
        ///     The junctions nothing ends at once the segments are gone. False when someone connected a road to a junction
        ///     that only exists because the action cut a segment in two: that one can't be put back in one piece.
        /// </summary>
        private bool FindEmptyJunctions(UndoAction action, HashSet<Entity> going, HashSet<Entity> edges, out List<NetRef> junctions)
        {
            junctions = new List<NetRef>();
            var ends = new HashSet<Entity>();
            foreach (Entity edge in edges)
            {
                Edge data = EntityManager.GetComponentData<Edge>(edge);
                ends.Add(data.m_Start);
                ends.Add(data.m_End);
            }

            foreach (Entity node in ends)
            {
                if (!EntityManager.Exists(node))
                {
                    continue;
                }

                if (_surroundings.EndingAt(node).All(going.Contains))
                {
                    // a building's own connection point stays with the building
                    if (!EntityManager.HasComponent<Owner>(node))
                    {
                        junctions.Add(NetRefs.Describe(EntityManager, node));
                    }
                }
                else if (action.RemovedEdges.Values.Any(removed => Cuts(node, removed)))
                {
                    return false;
                }
            }

            return true;
        }

        private bool Cuts(Entity node, EdgeData edge)
        {
            float3 at = EntityManager.GetComponentData<NetNode>(node).m_Position;
            float[] c = edge.Curve;
            var curve = new Colossal.Mathematics.Bezier4x3(new float3(c[0], c[1], c[2]), new float3(c[3], c[4], c[5]),
                new float3(c[6], c[7], c[8]), new float3(c[9], c[10], c[11]));
            return Colossal.Mathematics.MathUtils.Distance(curve, at, out _) < 1f &&
                   math.distance(at, curve.a) > 1f && math.distance(at, curve.d) > 1f;
        }

        private bool UpgradesUnchanged(UndoAction action)
        {
            var upgrades = World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>();
            foreach (UndoChange<EdgeUpgradeData> change in action.EdgeUpgrades.Values)
            {
                if (!NetRefs.Resolve(EntityManager, change.After.Edge, out Entity edge) || edge == Entity.Null ||
                    !IsState(upgrades.DescribeEdge(edge, null), change.After))
                {
                    return false;
                }
            }

            foreach (UndoChange<NodeUpgradeData> change in action.NodeUpgrades.Values)
            {
                if (!NetRefs.Resolve(EntityManager, change.After.Node, out Entity node) || node == Entity.Null)
                {
                    return false;
                }

                NodeUpgradeData now = upgrades.DescribeNode(node, null);
                if (now == null || UndoKeys.State(now) != UndoKeys.State(change.After))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsState(EdgeUpgradeData now, EdgeUpgradeData then) =>
            now != null && UndoKeys.State(now) == UndoKeys.State(then);

        private bool AreasUnchanged(UndoAction action)
        {
            foreach (AreaDataCmd area in action.CreatedAreas.Values)
            {
                Entity entity = AreaRefs.Resolve(EntityManager, _prefabSystem, KeyOf(area));
                if (entity == Entity.Null || UndoSurroundings.HasPolicies(EntityManager, entity))
                {
                    return false;
                }
            }

            return action.ReshapedAreas.Values.All(change =>
                AreaRefs.Resolve(EntityManager, _prefabSystem, KeyOf(change.After)) != Entity.Null);
        }

        private static AreaKey KeyOf(AreaDataCmd area)
        {
            var nodes = new float[area.Nodes.Length / 4 * 3];
            for (int i = 0; i < nodes.Length / 3; i++)
            {
                System.Array.Copy(area.Nodes, i * 4, nodes, i * 3, 3);
            }

            return new AreaKey { Prefab = area.Prefab, Nodes = nodes };
        }

        private static void PlanAreas(List<Step> steps, UndoAction action)
        {
            if (action.CreatedAreas.Count + action.RemovedAreas.Count + action.ReshapedAreas.Count == 0)
            {
                return;
            }

            AreaKey[] deleted = action.CreatedAreas.Values.Select(KeyOf).ToArray();
            AreaUpdate[] updated = action.ReshapedAreas.Values.Select(c => new AreaUpdate { Old = KeyOf(c.After), New = c.Before }).ToArray();
            AreaDataCmd[] created = action.RemovedAreas.Values.ToArray();
            for (int i = 0; i < math.max(math.max(deleted.Length, updated.Length), created.Length); i += Inbound.MaxAreasPerCommand)
            {
                Plan(steps, new AreaChangeCommand
                {
                    Deleted = deleted.Skip(i).Take(Inbound.MaxAreasPerCommand).ToArray(),
                    Updated = updated.Skip(i).Take(Inbound.MaxAreasPerCommand).ToArray(),
                    Created = created.Skip(i).Take(Inbound.MaxAreasPerCommand).ToArray()
                }, AreaApplySystem.Pending);
            }
        }

        /// <summary>
        ///     Whether something that wasn't there stands where the action removed something.
        /// </summary>
        private bool InTheWay(UndoAction action, HashSet<Entity> going)
        {
            bool IsNew(string removed, Dictionary<string, Entity> now)
            {
                action.Overlapping.TryGetValue(removed, out HashSet<string> then);
                return now.Any(other => !going.Contains(other.Value) && (then == null || !then.Contains(other.Key)));
            }

            foreach (KeyValuePair<string, EdgeData> removed in action.RemovedEdges)
            {
                if (IsNew(removed.Key, _surroundings.Overlapping(removed.Value)))
                {
                    return true;
                }
            }

            foreach (KeyValuePair<string, DefinitionData[]> removed in action.RemovedObjects)
            {
                DefinitionData main = removed.Value[0];
                var there = new NetRef { Kind = 3, Prefab = main.Prefab, A = main.Object.Position };
                if (IsNew(removed.Key, _surroundings.Overlapping(main)) ||
                    (NetRefs.Resolve(EntityManager, there, out Entity same, _prefabSystem) && same != Entity.Null && !going.Contains(same)))
                {
                    return true;
                }
            }

            return DistrictInTheWay(action);
        }

        // districts can't overlap; other areas can
        private bool DistrictInTheWay(UndoAction action)
        {
            var back = new List<float[]>();
            var ignored = new HashSet<Entity>();
            foreach (AreaDataCmd area in action.RemovedAreas.Values.Concat(action.ReshapedAreas.Values.Select(c => c.Before)))
            {
                Entity prefab = PrefabLookup.Find(EntityManager, _prefabSystem, area.Prefab);
                if (prefab != Entity.Null && EntityManager.HasComponent<DistrictData>(prefab))
                {
                    back.Add(Outline(area.Nodes, 4));
                }
            }

            if (back.Count == 0)
            {
                return false;
            }

            foreach (AreaDataCmd area in action.CreatedAreas.Values.Concat(action.ReshapedAreas.Values.Select(c => c.After)))
            {
                ignored.Add(AreaRefs.Resolve(EntityManager, _prefabSystem, KeyOf(area)));
            }

            using (EntityQuery query = EntityManager.CreateEntityQuery(new EntityQueryDesc
                   {
                       All = new[] { ComponentType.ReadOnly<District>(), ComponentType.ReadOnly<AreaNode>() },
                       None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
                   }))
            using (NativeArray<Entity> districts = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity district in districts)
                {
                    if (!ignored.Contains(district))
                    {
                        float[] outline = Outline(AreaRefs.Positions(EntityManager.GetBuffer<AreaNode>(district, true)), 3);
                        if (back.Any(b => UndoOutline.Overlap(b, outline)))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static float[] Outline(float[] nodes, int stride)
        {
            var outline = new float[nodes.Length / stride * 2];
            for (int i = 0; i < outline.Length / 2; i++)
            {
                outline[i * 2] = nodes[i * stride];
                outline[i * 2 + 1] = nodes[i * stride + 2];
            }

            return outline;
        }

        /// <summary>
        ///     The old zoning of the cells that still have the action's zoning and nothing built on them.
        /// </summary>
        private List<ZoneCellsCommand> Zones(UndoAction action, out int kept)
        {
            kept = 0;
            var commands = new List<ZoneCellsCommand>();
            if (action.Zones.Count == 0)
            {
                return commands;
            }

            List<UndoZoneBlock> blocks = action.Zones.Values.ToList();
            Entity[] entities = World.GetOrCreateSystemManaged<ZoneApplySystem>().FindBlocks(blocks.ConvertAll(b => b.Block));
            var zoneSystem = World.GetOrCreateSystemManaged<ZoneSystem>();
            for (int i = 0; i < blocks.Count; i++)
            {
                if (entities[i] == Entity.Null)
                {
                    // the road was changed, and its cells with it
                    kept += blocks[i].Cells.Count;
                    continue;
                }

                DynamicBuffer<Cell> now = EntityManager.GetBuffer<Cell>(entities[i], true);
                var cells = new List<int>();
                var zones = new List<ushort>();
                var names = new List<string>();
                foreach (KeyValuePair<int, UndoChange<string>> cell in blocks[i].Cells)
                {
                    if (cell.Key >= now.Length || (now[cell.Key].m_State & CellFlags.Occupied) != 0 ||
                        ZoneLookup.Name(now[cell.Key].m_Zone, zoneSystem, _prefabSystem) != cell.Value.After)
                    {
                        kept++;
                        continue;
                    }

                    int name = names.IndexOf(cell.Value.Before);
                    if (name < 0)
                    {
                        name = names.Count;
                        names.Add(cell.Value.Before);
                    }

                    cells.Add(cell.Key);
                    zones.Add((ushort)name);
                }

                if (cells.Count > 0)
                {
                    ZoneCellsCommand block = blocks[i].Block;
                    commands.Add(new ZoneCellsCommand
                    {
                        PosX = block.PosX, PosY = block.PosY, PosZ = block.PosZ, DirX = block.DirX, DirY = block.DirY,
                        SizeX = block.SizeX, SizeY = block.SizeY,
                        Cells = cells.ToArray(), Zones = zones.ToArray(), ZoneNames = names.ToArray()
                    });
                }
            }

            return commands;
        }
    }
}
