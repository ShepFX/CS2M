using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;
using AreaDataCmd = CS2M.BaseGame.Commands.AreaData;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Puts right what differs in a joiner's city without downloading it again. The joiner asks the host for a
    ///     list of what it has in the parts that differ, twice a few seconds apart: what one game has and the other
    ///     doesn't in both is really wrong, and not an edit on its way. Then it removes what the host doesn't have
    ///     and builds what's missing, with the same systems that apply other players' edits.
    ///     Transport lines, upgraded, attached, destroyed or abandoned buildings and districts with policies aren't repaired
    ///     like this. <see cref="DesyncSystem" /> starts a repair, checks whether it helped, and otherwise offers a resync.
    /// </summary>
    public partial class CityRepairSystem : GameSystemBase
    {
        public static readonly InboundQueue<CommandBase> Pending = new InboundQueue<CommandBase>("CityRepairSystem", 64, 4);

        /// <summary>The most things listed at once.</summary>
        public const int MaxListed = 30000;

        /// <summary>With more differences than this a resync is the better way.</summary>
        public const int MaxItems = 300;

        private const float AnswerTimeout = 20f;
        private const float SecondLookAfter = 5f;
        private const float ReattachInterval = 0.5f;
        private const float ReattachTimeout = 10f;

        // host: how often a joiner may ask for a list, and how many lists it remembers
        private const float ListInterval = 3f;
        private const int MaxLists = 8;

        // host: the joiner's game needs a moment to make the zone blocks along new roads
        private const float ZoningDelay = 2f;

        private enum Step { Idle, FirstList, Waiting, SecondList, Parts, Done, Failed }

        private static Step _step;
        private static HashSet<int> _buckets;

        /// <summary>Joiner: whether a repair is going on.</summary>
        public static bool Working => _step != Step.Idle && _step != Step.Done && _step != Step.Failed;

        private PrefabSystem _prefabSystem;
        private CityItems _items;
        private readonly System.Random _random = new System.Random();

        // joiner
        private int _token;
        private float _since;
        private List<CityItem> _missing;
        private HashSet<Entity> _extra;

        // stops and the like on removed segments, until the new segment is there
        private class Detached
        {
            public Entity Entity;
            public Entity NetPrefab;
            public float Distance;
            public float Until;
        }

        private readonly List<Detached> _detached = new List<Detached>();
        private float _nextReattach;

        // host
        private readonly Dictionary<int, List<Entity>> _lists = new Dictionary<int, List<Entity>>();
        private readonly Queue<int> _listOrder = new Queue<int>();
        private readonly Dictionary<int, float> _lastList = new Dictionary<int, float>();
        private readonly List<KeyValuePair<float, List<Entity>>> _zoning = new List<KeyValuePair<float, List<Entity>>>();

        /// <summary>
        ///     Joiner: starts repairing these buckets of the fingerprint.
        /// </summary>
        public static void Start(int[] buckets)
        {
            _buckets = new HashSet<int>(buckets.Where(b => CityFingerprint.KindOf(b) != FingerprintKind.Lines));
            _step = _buckets.Count > 0 ? Step.FirstList : Step.Failed;
        }

        /// <summary>
        ///     Joiner: whether a repair has ended since the last call, and whether it went through.
        /// </summary>
        public static bool TakeResult(out bool repaired)
        {
            repaired = _step == Step.Done;
            if (_step != Step.Done && _step != Step.Failed)
            {
                return false;
            }

            _step = Step.Idle;
            return true;
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _items = new CityItems(EntityManager, _prefabSystem);
        }

        protected override void OnUpdate()
        {
            MultiplayerRole role = Command.CurrentRole;
            if (role == MultiplayerRole.None)
            {
                Reset();
                return;
            }

            try
            {
                while (Pending.TryDequeue(out CommandBase command))
                {
                    switch (command)
                    {
                        case RepairRequestCommand request when role == MultiplayerRole.Server:
                            SendList(request);
                            break;
                        case RepairPartsRequestCommand request when role == MultiplayerRole.Server:
                            SendParts(request);
                            break;
                        case RepairListCommand list when role == MultiplayerRole.Client && list.Token == _token:
                            ReceiveList(list);
                            break;
                        case RepairPartsCommand parts when role == MultiplayerRole.Client && parts.Token == _token:
                            if (_step == Step.Parts)
                            {
                                ReceiveParts(parts);
                            }

                            break;
                    }
                }

                if (role == MultiplayerRole.Server)
                {
                    SendZoning();
                }
                else
                {
                    UpdateJoiner();
                }
            }
            catch (Exception e)
            {
                Inbound.Failed(nameof(CityRepairSystem), e);
                if (Working)
                {
                    End(false, "it went wrong");
                }
            }
        }

        private void Reset()
        {
            Pending.Clear();
            _step = Step.Idle;
            _token = 0;
            _missing = null;
            _extra = null;
            _detached.Clear();
            _lists.Clear();
            _listOrder.Clear();
            _lastList.Clear();
            _zoning.Clear();
            _items.Forget();
        }

        // ---------- host ----------

        private void SendList(RepairRequestCommand request)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_lastList.TryGetValue(request.SenderId, out float last) && now - last < ListInterval)
            {
                return;
            }

            _lastList[request.SenderId] = now;
            var items = new List<CityItem>();
            var entities = new List<Entity>();
            _items.List(new HashSet<int>(request.Buckets), items, entities);
            if (items.Count > MaxListed)
            {
                BaseGameLog.Info($"Player {request.SenderId} asked for a list of {items.Count} things to repair their city: too many");
                Command.SendToClients?.Invoke(new RepairListCommand { Token = request.Token });
                return;
            }

            if (!_lists.ContainsKey(request.Token))
            {
                _listOrder.Enqueue(request.Token);
            }

            _lists[request.Token] = entities;
            while (_listOrder.Count > MaxLists)
            {
                _lists.Remove(_listOrder.Dequeue());
            }

            var names = new List<string>();
            var indices = new Dictionary<string, int>();
            var list = new RepairListCommand
            {
                Token = request.Token, Name = new int[items.Count], X = new float[items.Count], Z = new float[items.Count],
                Size = new float[items.Count], Height = new float[items.Count]
            };
            for (int i = 0; i < items.Count; i++)
            {
                if (!indices.TryGetValue(items[i].Name, out int name))
                {
                    indices[items[i].Name] = name = names.Count;
                    names.Add(items[i].Name);
                }

                list.Name[i] = name;
                list.X[i] = items[i].X;
                list.Z[i] = items[i].Z;
                list.Size[i] = items[i].Size;
                list.Height[i] = items[i].Height;
            }

            list.Names = names.ToArray();
            Command.SendToClients?.Invoke(list);
        }

        private void SendParts(RepairPartsRequestCommand request)
        {
            // each list is used once, so asking again and again costs nothing
            if (!_lists.TryGetValue(request.Token, out List<Entity> entities))
            {
                return;
            }

            entities = new List<Entity>(entities);
            _lists[request.Token].Clear();
            var edges = new List<EdgeData>();
            var edgeEntities = new List<Entity>();
            var upgrades = new List<EdgeUpgradeData>();
            var buildings = new List<RepairBuilding>();
            var areas = new List<AreaDataCmd>();
            var incomplete = new HashSet<int>();
            var netDiff = World.GetOrCreateSystemManaged<NetDiffCaptureSystem>();
            var roadUpgrades = World.GetOrCreateSystemManaged<RoadUpgradeCaptureSystem>();
            var lotBuildings = World.GetOrCreateSystemManaged<LotBuildingCaptureSystem>();
            var areaCapture = World.GetOrCreateSystemManaged<AreaCaptureSystem>();
            foreach (int item in request.Items.Distinct())
            {
                Entity entity = item < entities.Count ? entities[item] : Entity.Null;
                if (!EntityManager.Exists(entity) || EntityManager.HasComponent<Deleted>(entity))
                {
                    // removed since the list was made; the joiner hears of that as usual
                    continue;
                }

                FingerprintKind kind = KindOf(entity);
                if (kind == FingerprintKind.Networks)
                {
                    EdgeData edge = netDiff.DescribeEdge(entity);
                    if (edge == null)
                    {
                        incomplete.Add((int)kind);
                        continue;
                    }

                    edges.Add(edge);
                    edgeEntities.Add(entity);
                    EdgeUpgradeData upgrade = IsUpgraded(entity) ? roadUpgrades.DescribeEdge(entity, null) : null;
                    if (upgrade != null)
                    {
                        upgrades.Add(upgrade);
                    }
                }
                else if (kind == FingerprintKind.Areas)
                {
                    AreaDataCmd area = HasItems<Game.Policies.Policy>(entity) ? null : areaCapture.Describe(entity, Entity.Null);
                    if (area == null)
                    {
                        incomplete.Add((int)kind);
                        continue;
                    }

                    areas.Add(area);
                }
                else
                {
                    bool plain = !HasItems<InstalledUpgrade>(entity) && !EntityManager.HasComponent<Destroyed>(entity) &&
                                 !EntityManager.HasComponent<Abandoned>(entity) &&
                                 !EntityManager.HasComponent<Game.Objects.Attached>(entity) &&
                                 !EntityManager.HasComponent<Game.Objects.Attachment>(entity);
                    List<DefinitionData> definitions = plain ? lotBuildings.Describe(entity) : null;
                    if (definitions == null || definitions.Count > Inbound.MaxDefinitionsPerCommand)
                    {
                        incomplete.Add((int)kind);
                        continue;
                    }

                    buildings.Add(new RepairBuilding
                    {
                        Grown = kind == FingerprintKind.GrownBuildings, Definitions = definitions.ToArray()
                    });
                }
            }

            Command.SendToClients?.Invoke(new RepairPartsCommand
            {
                Token = request.Token, Edges = edges.ToArray(), Upgrades = upgrades.ToArray(), Buildings = buildings.ToArray(),
                Areas = areas.ToArray(), Incomplete = incomplete.ToArray()
            });
            if (edgeEntities.Count > 0)
            {
                _zoning.Add(new KeyValuePair<float, List<Entity>>(UnityEngine.Time.realtimeSinceStartup + ZoningDelay, edgeEntities));
            }

            BaseGameLog.Info($"Repair of player {request.SenderId}'s city sent: {edges.Count} road or pipe segment(s), " +
                             $"{buildings.Count} building(s), {areas.Count} area(s); {incomplete.Count} kind(s) incomplete");
        }

        private void SendZoning()
        {
            for (int i = _zoning.Count - 1; i >= 0; i--)
            {
                if (UnityEngine.Time.realtimeSinceStartup < _zoning[i].Key)
                {
                    continue;
                }

                List<Entity> edges = _zoning[i].Value;
                _zoning.RemoveAt(i);
                var netDiff = World.GetOrCreateSystemManaged<NetDiffCaptureSystem>();
                var sent = new HashSet<Entity>();
                foreach (Entity edge in edges)
                {
                    netDiff.SendZoning(edge, sent);
                }
            }
        }

        private bool IsUpgraded(Entity edge) => EntityManager.HasComponent<Upgraded>(edge) || HasItems<SubReplacement>(edge);

        private bool HasItems<T>(Entity entity) where T : unmanaged, IBufferElementData =>
            EntityManager.HasBuffer<T>(entity) && EntityManager.GetBuffer<T>(entity, true).Length > 0;

        private FingerprintKind KindOf(Entity entity)
        {
            if (EntityManager.HasComponent<Edge>(entity))
            {
                return FingerprintKind.Networks;
            }

            if (EntityManager.HasComponent<Area>(entity))
            {
                return FingerprintKind.Areas;
            }

            return NetRefs.IsGrown(EntityManager, EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab)
                ? FingerprintKind.GrownBuildings
                : FingerprintKind.PlacedBuildings;
        }

        // ---------- joiner ----------

        private void UpdateJoiner()
        {
            Reattach();
            float waited = UnityEngine.Time.realtimeSinceStartup - _since;
            if (_step == Step.FirstList && _token == 0)
            {
                Ask();
            }
            else if (_step == Step.Waiting && waited >= SecondLookAfter)
            {
                _step = Step.SecondList;
                Ask();
            }
            else if (Working && _step != Step.Waiting && waited > AnswerTimeout)
            {
                End(false, "the host didn't answer");
            }
        }

        private void Ask()
        {
            _token = _random.Next(1, int.MaxValue);
            _since = UnityEngine.Time.realtimeSinceStartup;
            Command.SendToServer?.Invoke(new RepairRequestCommand { Token = _token, Buckets = _buckets.ToArray() });
        }

        private void ReceiveList(RepairListCommand list)
        {
            if (_step != Step.FirstList && _step != Step.SecondList)
            {
                return;
            }

            if (list.Names == null)
            {
                End(false, "there is too much to compare");
                return;
            }

            var host = new List<CityItem>(list.Name.Length);
            for (int i = 0; i < list.Name.Length; i++)
            {
                host.Add(new CityItem
                {
                    Name = list.Names[list.Name[i]], X = list.X[i], Z = list.Z[i], Size = list.Size[i], Height = list.Height[i]
                });
            }

            var here = new List<CityItem>();
            var entities = new List<Entity>();
            _items.List(_buckets, here, entities);
            ItemMatcher.Compare(host, here, out List<int> missing, out List<int> extra);
            if (_step == Step.FirstList)
            {
                _missing = missing.ConvertAll(i => host[i]);
                _extra = new HashSet<Entity>(extra.Select(i => entities[i]));
                _since = UnityEngine.Time.realtimeSinceStartup;
                _step = Step.Waiting;
                return;
            }

            // only what was wrong both times
            ItemMatcher.Compare(missing.ConvertAll(i => host[i]), _missing, out List<int> onlyNow, out _);
            var recent = new HashSet<int>(onlyNow);
            int[] wanted = missing.Where((item, i) => !recent.Contains(i)).ToArray();
            _extra.IntersectWith(extra.Select(i => entities[i]));
            if (wanted.Length + _extra.Count > MaxItems)
            {
                End(false, $"{wanted.Length} things are missing and {_extra.Count} are too many, which is more than can be repaired");
            }
            else if (wanted.Length > 0)
            {
                _step = Step.Parts;
                _since = UnityEngine.Time.realtimeSinceStartup;
                Command.SendToServer?.Invoke(new RepairPartsRequestCommand { Token = _token, Items = wanted });
            }
            else
            {
                int removed = Remove(_extra);
                End(true, $"{removed} thing(s) the host doesn't have removed");
            }
        }

        private void ReceiveParts(RepairPartsCommand parts)
        {
            // something that couldn't be sent may be the host's version of something that is in the wrong place
            // here, so nothing of that kind is removed
            var incomplete = new HashSet<int>(parts.Incomplete ?? new int[0]);
            _extra.RemoveWhere(entity => !EntityManager.Exists(entity) || incomplete.Contains((int)KindOf(entity)));
            int removed = Remove(_extra);
            int edges = parts.Edges?.Length ?? 0, buildings = parts.Buildings?.Length ?? 0, areas = parts.Areas?.Length ?? 0;
            if (edges > 0)
            {
                NetDiffApplySystem.Pending.Enqueue(new NetDiffCommand { CreatedEdges = parts.Edges });
            }

            if (parts.Upgrades?.Length > 0)
            {
                // waits until the segments are there
                RoadUpgradeApplySystem.Pending.Enqueue(new RoadUpgradeCommand { Edges = parts.Upgrades });
            }

            foreach (RepairBuilding building in parts.Buildings ?? new RepairBuilding[0])
            {
                if (building.Grown)
                {
                    HostAuthoritySystem.Pending.Enqueue(new GrowCommand { Definitions = building.Definitions });
                }
                else
                {
                    PlaceApplySystem.Pending.Enqueue(new PlaceCommand { Definitions = building.Definitions });
                }
            }

            for (int i = 0; i < areas; i += Inbound.MaxAreasPerCommand)
            {
                AreaApplySystem.Pending.Enqueue(new AreaChangeCommand
                {
                    Created = parts.Areas.Skip(i).Take(Inbound.MaxAreasPerCommand).ToArray()
                });
            }

            End(true, $"{edges} road or pipe segment(s), {buildings} building(s) and {areas} area(s) added, {removed} thing(s) removed" +
                      (incomplete.Count > 0 ? "; some can't be repaired this way" : ""));
        }

        private void End(bool repaired, string what)
        {
            _step = repaired ? Step.Done : Step.Failed;
            _token = 0;
            _missing = null;
            _extra = null;
            BaseGameLog.Info($"Repair {(repaired ? "done" : "not possible")}: {what}");
        }

        /// <summary>
        ///     Removes these as the bulldozer does, with the junctions no other segment uses.
        /// </summary>
        private int Remove(HashSet<Entity> targets)
        {
            var nodes = new HashSet<Entity>();
            int removed = 0;
            foreach (Entity entity in targets)
            {
                if (!EntityManager.Exists(entity) || EntityManager.HasComponent<Deleted>(entity))
                {
                    continue;
                }

                if (EntityManager.HasComponent<Edge>(entity))
                {
                    Edge edge = EntityManager.GetComponentData<Edge>(entity);
                    nodes.Add(edge.m_Start);
                    nodes.Add(edge.m_End);
                    Detach(entity);
                    NetRefs.Remove(EntityManager, entity);
                }
                else if (EntityManager.HasComponent<Area>(entity))
                {
                    World.GetOrCreateSystemManaged<AreaApplySystem>().Delete(entity);
                }
                else
                {
                    NetRefs.Remove(EntityManager, entity);
                }

                removed++;
            }

            var touching = new HashSet<Entity>();
            foreach (Entity node in nodes)
            {
                if (!EntityManager.Exists(node) || EntityManager.HasComponent<Deleted>(node))
                {
                    continue;
                }

                if (EntityManager.HasComponent<Owner>(node) || IsUsed(node, touching))
                {
                    NetRefs.MarkUpdated(EntityManager, node);
                }
                else
                {
                    NetRefs.Remove(EntityManager, node);
                }
            }

            foreach (Entity edge in touching)
            {
                NetRefs.MarkUpdated(EntityManager, edge);
            }

            return removed;
        }

        /// <summary>
        ///     Remembers what other things are attached to this segment: the game takes them off when it is removed,
        ///     and doesn't look for another one by itself.
        /// </summary>
        private void Detach(Entity edge)
        {
            if (!EntityManager.HasBuffer<Game.Objects.SubObject>(edge))
            {
                return;
            }

            Entity prefab = EntityManager.GetComponentData<PrefabRef>(edge).m_Prefab;
            Curve curve = EntityManager.GetComponentData<Curve>(edge);
            float now = UnityEngine.Time.realtimeSinceStartup;
            DynamicBuffer<Game.Objects.SubObject> objects = EntityManager.GetBuffer<Game.Objects.SubObject>(edge, true);
            for (int i = 0; i < objects.Length; i++)
            {
                Entity entity = objects[i].m_SubObject;
                bool owned = EntityManager.HasComponent<Owner>(entity) && EntityManager.GetComponentData<Owner>(entity).m_Owner == edge;
                if (owned || !EntityManager.HasComponent<Game.Objects.Transform>(entity) ||
                    !EntityManager.HasComponent<Game.Objects.Attached>(entity) ||
                    EntityManager.GetComponentData<Game.Objects.Attached>(entity).m_Parent != edge)
                {
                    continue;
                }

                float distance = MathUtils.Distance(curve.m_Bezier,
                    EntityManager.GetComponentData<Game.Objects.Transform>(entity).m_Position, out _);
                _detached.Add(new Detached { Entity = entity, NetPrefab = prefab, Distance = distance, Until = now + ReattachTimeout });
                _nextReattach = now + ReattachInterval;
            }
        }

        private void Reattach()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_detached.Count == 0 || now < _nextReattach)
            {
                return;
            }

            _nextReattach = now + ReattachInterval;
            _detached.RemoveAll(detached => Reattach(detached) || now > detached.Until);
        }

        /// <summary>
        ///     True when there is nothing left to do for it.
        /// </summary>
        private bool Reattach(Detached detached)
        {
            Entity entity = detached.Entity;
            if (!EntityManager.Exists(entity) || EntityManager.HasComponent<Deleted>(entity) ||
                !EntityManager.HasComponent<Game.Objects.Attached>(entity) ||
                EntityManager.GetComponentData<Game.Objects.Attached>(entity).m_Parent != Entity.Null)
            {
                return true;
            }

            float3 position = EntityManager.GetComponentData<Game.Objects.Transform>(entity).m_Position;
            Entity edge = NetRefs.SegmentBeside(EntityManager, position, detached.NetPrefab, detached.Distance + 1f, out float at);
            if (edge == Entity.Null)
            {
                return false;
            }

            EntityManager.SetComponentData(entity, new Game.Objects.Attached(edge, Entity.Null, at));
            NetRefs.MarkUpdated(EntityManager, entity);
            return true;
        }

        /// <summary>
        ///     Whether a segment ends at this junction. Those it only touches midway are added to
        ///     <paramref name="touching" />.
        /// </summary>
        private bool IsUsed(Entity node, HashSet<Entity> touching)
        {
            if (!EntityManager.HasBuffer<ConnectedEdge>(node))
            {
                return false;
            }

            bool used = false;
            DynamicBuffer<ConnectedEdge> connected = EntityManager.GetBuffer<ConnectedEdge>(node, true);
            for (int i = 0; i < connected.Length; i++)
            {
                Entity edge = connected[i].m_Edge;
                if (!EntityManager.Exists(edge) || EntityManager.HasComponent<Deleted>(edge))
                {
                    continue;
                }

                Edge ends = EntityManager.GetComponentData<Edge>(edge);
                if (ends.m_Start == node || ends.m_End == node)
                {
                    used = true;
                }
                else
                {
                    touching.Add(edge);
                }
            }

            return used;
        }
    }
}
