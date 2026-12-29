using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using CS2M.BaseGame.Commands;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Transform = Game.Objects.Transform;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     Looks at what is on, along and around something, to tell whether anyone built there since an action. By
    ///     name and position, because an undo gives what it brings back new entities.
    /// </summary>
    internal class UndoSurroundings
    {
        // networks on or above the ground, which can't run through each other or through a building
        private const Layer Surface = Layer.Road | Layer.TrainTrack | Layer.TramTrack | Layer.SubwayTrack | Layer.Pathway | Layer.Waterway |
                                      Layer.Taxiway | Layer.PublicTransportRoad;

        // things further apart than this in height pass over each other
        private const float Clearance = 5f;
        private const float SampleDistance = 4f;

        private readonly EntityManager _em;
        private readonly PrefabSystem _prefabs;

        public UndoSurroundings(EntityManager em, PrefabSystem prefabs)
        {
            _em = em;
            _prefabs = prefabs;
        }

        public static bool HasPolicies(EntityManager em, Entity entity) =>
            em.HasBuffer<Game.Policies.Policy>(entity) && em.GetBuffer<Game.Policies.Policy>(entity, true).Length > 0;

        private bool Live(Entity entity) =>
            entity != Entity.Null && _em.Exists(entity) && !_em.HasComponent<Deleted>(entity) && !_em.HasComponent<Temp>(entity);

        private string Name(Entity entity) => PrefabLookup.Name(_prefabs, _em.GetComponentData<PrefabRef>(entity).m_Prefab);

        private string EdgeKey(Entity edge)
        {
            Bezier4x3 b = _em.GetComponentData<Curve>(edge).m_Bezier;
            return UndoKeys.Edge(Name(edge), new[] { b.a.x, b.a.y, b.a.z, 0f, 0f, 0f, 0f, 0f, 0f, b.d.x, b.d.y, b.d.z });
        }

        // without the prefab: a building that levels up is still the same one
        private string PlaceKey(Entity entity) => UndoKeys.Object("", NetRefs.F(_em.GetComponentData<Transform>(entity).m_Position));

        // ---------- what belongs to something that is there ----------

        /// <summary>
        ///     Along a segment: the buildings that use it, its zoned cells, its upgrades.
        /// </summary>
        public HashSet<string> OfEdge(Entity edge, Systems.RoadUpgradeCaptureSystem upgrades)
        {
            var items = new HashSet<string>();
            if (_em.HasBuffer<ConnectedBuilding>(edge))
            {
                foreach (ConnectedBuilding connected in _em.GetBuffer<ConnectedBuilding>(edge, true))
                {
                    if (Live(connected.m_Building) && _em.HasComponent<Transform>(connected.m_Building))
                    {
                        items.Add("building " + PlaceKey(connected.m_Building));
                    }
                }
            }

            if (_em.HasBuffer<SubBlock>(edge))
            {
                foreach (SubBlock sub in _em.GetBuffer<SubBlock>(edge, true))
                {
                    if (!Live(sub.m_SubBlock) || !_em.HasBuffer<Cell>(sub.m_SubBlock) || !_em.HasComponent<Block>(sub.m_SubBlock))
                    {
                        continue;
                    }

                    Block block = _em.GetComponentData<Block>(sub.m_SubBlock);
                    DynamicBuffer<Cell> cells = _em.GetBuffer<Cell>(sub.m_SubBlock, true);
                    for (int i = 0; i < cells.Length; i++)
                    {
                        if (cells[i].m_Zone.m_Index != 0)
                        {
                            float3 at = ZoneUtils.GetCellPosition(block, new int2(i % block.m_Size.x, i / block.m_Size.x));
                            items.Add($"zone {cells[i].m_Zone.m_Index} {UndoKeys.Object("", NetRefs.F(new float3(at.x, 0f, at.z)))}");
                        }
                    }
                }
            }

            if (_em.HasComponent<Upgraded>(edge) || _em.HasBuffer<Game.Net.SubReplacement>(edge))
            {
                EdgeUpgradeData upgrade = upgrades.DescribeEdge(edge, null);
                if (upgrade != null)
                {
                    items.Add("upgrade " + UndoKeys.State(upgrade));
                }
            }

            return items;
        }

        /// <summary>
        ///     On a building or another object: its upgrades, networks connected to its own, lines that stop there, damage.
        /// </summary>
        public HashSet<string> OfObject(Entity entity)
        {
            var items = new HashSet<string>();
            if (_em.HasComponent<Destroyed>(entity))
            {
                items.Add("destroyed");
            }

            if (_em.HasBuffer<InstalledUpgrade>(entity))
            {
                foreach (InstalledUpgrade upgrade in _em.GetBuffer<InstalledUpgrade>(entity, true))
                {
                    if (Live(upgrade.m_Upgrade) && _em.HasComponent<Transform>(upgrade.m_Upgrade))
                    {
                        items.Add("upgrade " + Name(upgrade.m_Upgrade) + PlaceKey(upgrade.m_Upgrade));
                    }
                }
            }

            if (_em.HasBuffer<Game.Net.SubNet>(entity))
            {
                foreach (Game.Net.SubNet net in _em.GetBuffer<Game.Net.SubNet>(entity, true))
                {
                    foreach (Entity edge in EndingAt(net.m_SubNet))
                    {
                        if (!_em.HasComponent<Owner>(edge) || _em.GetComponentData<Owner>(edge).m_Owner != entity)
                        {
                            items.Add("network " + EdgeKey(edge));
                        }
                    }
                }
            }

            AddLines(entity, items, 0);
            return items;
        }

        private void AddLines(Entity entity, HashSet<string> items, int depth)
        {
            if (_em.HasBuffer<Game.Routes.ConnectedRoute>(entity) && _em.GetBuffer<Game.Routes.ConnectedRoute>(entity, true).Length > 0)
            {
                items.Add("line " + PlaceKey(entity));
            }

            if (depth < 3 && _em.HasBuffer<Game.Objects.SubObject>(entity))
            {
                foreach (Game.Objects.SubObject sub in _em.GetBuffer<Game.Objects.SubObject>(entity, true))
                {
                    if (Live(sub.m_SubObject) && _em.HasComponent<Transform>(sub.m_SubObject))
                    {
                        AddLines(sub.m_SubObject, items, depth + 1);
                    }
                }
            }
        }

        /// <summary>
        ///     The segments that end at this junction, not those it only touches.
        /// </summary>
        public List<Entity> EndingAt(Entity node)
        {
            var edges = new List<Entity>();
            if (Live(node) && _em.HasBuffer<ConnectedEdge>(node))
            {
                foreach (ConnectedEdge connected in _em.GetBuffer<ConnectedEdge>(node, true))
                {
                    if (!Live(connected.m_Edge))
                    {
                        continue;
                    }

                    Edge ends = _em.GetComponentData<Edge>(connected.m_Edge);
                    if (ends.m_Start == node || ends.m_End == node)
                    {
                        edges.Add(connected.m_Edge);
                    }
                }
            }

            return edges;
        }

        // ---------- what is where something was ----------

        /// <summary>
        ///     The buildings and networks that run into this segment.
        /// </summary>
        public Dictionary<string, Entity> Overlapping(EdgeData data)
        {
            var found = new Dictionary<string, Entity>();
            Entity prefab = PrefabLookup.Find(_em, _prefabs, data.Prefab);
            if (prefab == Entity.Null || !_em.HasComponent<NetData>(prefab))
            {
                return found;
            }

            float[] c = data.Curve;
            var curve = new Bezier4x3(new float3(c[0], c[1], c[2]), new float3(c[3], c[4], c[5]),
                new float3(c[6], c[7], c[8]), new float3(c[9], c[10], c[11]));
            NetData net = _em.GetComponentData<NetData>(prefab);
            bool surface = (net.m_RequiredLayers & Surface) != 0;
            float width = Width(prefab);
            Bounds3 bounds = MathUtils.Bounds(curve);
            foreach (Entity other in Near(true, bounds, width / 2f))
            {
                if (!_em.HasComponent<Edge>(other) || !_em.HasComponent<Curve>(other) || !Live(other) || _em.HasComponent<Owner>(other))
                {
                    continue;
                }

                Entity otherPrefab = _em.GetComponentData<PrefabRef>(other).m_Prefab;
                NetData otherNet = _em.GetComponentData<NetData>(otherPrefab);
                float apart = (width + Width(otherPrefab)) / 2f;
                if ((surface && (otherNet.m_RequiredLayers & Surface) != 0 || NetUtils.CanConnect(net, otherNet)) &&
                    RunsInto(curve, _em.GetComponentData<Curve>(other).m_Bezier, apart))
                {
                    found[EdgeKey(other)] = other;
                }
            }

            if (surface)
            {
                foreach (Entity other in Near(false, bounds, width / 2f))
                {
                    if (LotOf(other, out UndoLot lot, out float height) && RunsInto(curve, lot, height, width / 2f))
                    {
                        found[PlaceKey(other)] = other;
                    }
                }
            }

            return found;
        }

        /// <summary>
        ///     The buildings and networks on a building's lot, or where a tree or another object stood.
        /// </summary>
        public Dictionary<string, Entity> Overlapping(DefinitionData data)
        {
            var found = new Dictionary<string, Entity>();
            Entity prefab = PrefabLookup.Find(_em, _prefabs, data.Prefab);
            if (prefab == Entity.Null)
            {
                return found;
            }

            float3 position = NetRefs.V3(data.Object.Position);
            bool building = Lot(prefab, new Transform(position, Systems.Definitions.Q(data.Object.Rotation)), out UndoLot lot);
            float reach = building ? lot.HalfWidth + lot.HalfDepth : 1f;
            var bounds = new Bounds3(position - new float3(reach, 0f, reach), position + new float3(reach, 0f, reach));
            foreach (Entity other in Near(false, bounds, 0f))
            {
                if (LotOf(other, out UndoLot otherLot, out _) &&
                    (building ? lot.Shrunk(0.5f).Overlaps(otherLot.Shrunk(0.5f)) : otherLot.Shrunk(0.5f).Contains(position.x, position.z)))
                {
                    found[PlaceKey(other)] = other;
                }
            }

            foreach (Entity other in Near(true, bounds, 0f))
            {
                if (!_em.HasComponent<Edge>(other) || !_em.HasComponent<Curve>(other) || !Live(other) || _em.HasComponent<Owner>(other))
                {
                    continue;
                }

                Entity otherPrefab = _em.GetComponentData<PrefabRef>(other).m_Prefab;
                if ((_em.GetComponentData<NetData>(otherPrefab).m_RequiredLayers & Surface) == 0)
                {
                    continue;
                }

                Bezier4x3 curve = _em.GetComponentData<Curve>(other).m_Bezier;
                float half = Width(otherPrefab) / 2f;
                bool inTheWay;
                if (building)
                {
                    inTheWay = RunsInto(curve, lot, position.y, half);
                }
                else
                {
                    inTheWay = MathUtils.Distance(curve.xz, position.xz, out float at) < half &&
                               math.abs(MathUtils.Position(curve, at).y - position.y) < Clearance;
                }

                if (inTheWay)
                {
                    found[EdgeKey(other)] = other;
                }
            }

            return found;
        }

        private float Width(Entity netPrefab) =>
            _em.HasComponent<NetGeometryData>(netPrefab) ? _em.GetComponentData<NetGeometryData>(netPrefab).m_DefaultWidth : 1f;

        private static int Samples(Bezier4x3 curve) => math.clamp((int)math.ceil(MathUtils.Length(curve) / SampleDistance), 2, 256);

        // Segments that meet at a junction come close near it, so the ends don't count; the middle always does
        private static bool RunsInto(Bezier4x3 curve, Bezier4x3 other, float apart)
        {
            int samples = Samples(curve) / 2 * 2;
            for (int i = 0; i <= samples; i++)
            {
                float3 at = MathUtils.Position(curve, i / (float)samples);
                if (i != samples / 2 && math.min(math.distance(at.xz, curve.a.xz), math.distance(at.xz, curve.d.xz)) < apart + 4f)
                {
                    continue;
                }

                // half a metre less, for ones built side by side
                if (MathUtils.Distance(other.xz, at.xz, out float t) < apart - 0.5f &&
                    math.abs(MathUtils.Position(other, t).y - at.y) < Clearance)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool RunsInto(Bezier4x3 curve, UndoLot lot, float height, float halfWidth)
        {
            int samples = Samples(curve);
            for (int i = 0; i <= samples; i++)
            {
                float3 at = MathUtils.Position(curve, i / (float)samples);
                // a building stands right at the edge of its road
                if (math.abs(at.y - height) < Clearance && lot.Shrunk(1f).Contains(at.x, at.z, math.max(0f, halfWidth - 0.5f)))
                {
                    return true;
                }
            }

            return false;
        }

        private bool LotOf(Entity entity, out UndoLot lot, out float height)
        {
            lot = default;
            height = 0f;
            if (!Live(entity) || !_em.HasComponent<Building>(entity) || !_em.HasComponent<Transform>(entity) || !_em.HasComponent<PrefabRef>(entity))
            {
                return false;
            }

            Transform transform = _em.GetComponentData<Transform>(entity);
            height = transform.m_Position.y;
            return Lot(_em.GetComponentData<PrefabRef>(entity).m_Prefab, transform, out lot);
        }

        private bool Lot(Entity prefab, Transform transform, out UndoLot lot)
        {
            lot = default;
            if (!_em.HasComponent<BuildingData>(prefab))
            {
                return false;
            }

            int2 size = _em.GetComponentData<BuildingData>(prefab).m_LotSize;
            float2 right = math.normalizesafe(math.mul(transform.m_Rotation, new float3(1f, 0f, 0f)).xz, new float2(1f, 0f));
            lot = new UndoLot
            {
                X = transform.m_Position.x, Z = transform.m_Position.z, DirX = right.x, DirZ = right.y,
                HalfWidth = size.x * 4f, HalfDepth = size.y * 4f
            };
            return true;
        }

        private struct Collector : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>, IUnsafeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            public Bounds2 Bounds;
            public NativeList<Entity> Found;

            public bool Intersect(QuadTreeBoundsXZ bounds) => MathUtils.Intersect(bounds.m_Bounds.xz, Bounds);

            public void Iterate(QuadTreeBoundsXZ bounds, Entity item)
            {
                if (MathUtils.Intersect(bounds.m_Bounds.xz, Bounds))
                {
                    Found.Add(item);
                }
            }
        }

        private List<Entity> Near(bool networks, Bounds3 bounds, float margin)
        {
            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree;
            JobHandle deps;
            if (networks)
            {
                tree = _em.World.GetOrCreateSystemManaged<Game.Net.SearchSystem>().GetNetSearchTree(true, out deps);
            }
            else
            {
                tree = _em.World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>().GetStaticSearchTree(true, out deps);
            }

            deps.Complete();
            var collector = new Collector
            {
                Bounds = new Bounds2(bounds.min.xz - margin, bounds.max.xz + margin), Found = new NativeList<Entity>(64, Allocator.Temp)
            };
            tree.Iterate(ref collector);
            var found = new List<Entity>(collector.Found.Length);
            for (int i = 0; i < collector.Found.Length; i++)
            {
                found.Add(collector.Found[i]);
            }

            collector.Found.Dispose();
            return found;
        }
    }
}
