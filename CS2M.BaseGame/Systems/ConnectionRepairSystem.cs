using System.Collections.Generic;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using CS2M.API.Commands;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using BuildingNet = Game.Net.SubNet;
using PrefabNet = Game.Prefabs.SubNet;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Connects pipes and power lines to the buildings they end at. A building's connection point is a junction
    ///     that belongs to it, which the player's own tool takes care of. When the parts are rebuilt in another game,
    ///     the pipe can end at a junction of its own at the same spot, or at one that doesn't belong to the building:
    ///     it looks connected, but nothing flows.
    ///     Runs a moment after other players' building work arrives, and once when a session starts, which also
    ///     repairs what was left like that in the city. It goes through all buildings, a little every frame.
    /// </summary>
    public partial class ConnectionRepairSystem : GameSystemBase
    {
        private const float Delay = 1f;
        private const float SameSpot = 0.5f;

        // the ground, and with it the connection point, can be a little higher or lower in another game
        private const float HeightDifference = 5f;

        // two junctions at one spot are only the same connection if they're about as high
        private const float DuplicateHeight = 2f;

        private const Layer Utilities = Layer.WaterPipe | Layer.SewagePipe | Layer.PowerlineLow | Layer.PowerlineHigh;

        private static float _due = float.MaxValue;

        private struct ConnectionPoint
        {
            public float3 Position;
            public Entity Net;

            // a connector: a junction without a segment
            public bool Single;
        }

        private readonly HashSet<Entity> _reported = new HashSet<Entity>();

        private EntityQuery _buildings;
        private EntityArchetype _archetype;
        private bool _inSession;

        // the pass that is under way, or null. It stops for this frame wherever it yields
        private IEnumerator<bool> _pass;
        private FrameBudget _budget;

        // of each building type met in this pass; few have any
        private readonly Dictionary<Entity, List<ConnectionPoint>> _points = new Dictionary<Entity, List<ConnectionPoint>>();

        /// <summary>
        ///     Something another player built was just queued here.
        /// </summary>
        public static void CheckSoon() => _due = UnityEngine.Time.realtimeSinceStartup + Delay;

        protected override void OnCreate()
        {
            base.OnCreate();
            _buildings = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<BuildingNet>()
                },
                Any = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Game.Buildings.Extension>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _archetype = EntityManager.CreateArchetype(
                ComponentType.ReadWrite<CreationDefinition>(),
                ComponentType.ReadWrite<NetCourse>(),
                ComponentType.ReadWrite<Updated>(),
                ComponentType.ReadWrite<Deleted>());
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole == MultiplayerRole.None)
            {
                _inSession = false;
                Stop();
                return;
            }

            if (!_inSession)
            {
                _inSession = true;
                _reported.Clear();
                CheckSoon();
            }

            // what arrives during a pass gets one of its own afterwards
            if (_pass == null && UnityEngine.Time.realtimeSinceStartup >= _due)
            {
                _due = float.MaxValue;
                _pass = Check();
            }

            if (_pass == null)
            {
                return;
            }

            _budget = FrameBudget.Start();
            bool more = false;
            try
            {
                more = _pass.MoveNext();
            }
            catch (System.Exception e)
            {
                Inbound.Failed(nameof(ConnectionRepairSystem), e);
            }

            if (!more)
            {
                Stop();
            }
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Stop();
        }

        protected override void OnDestroy()
        {
            Stop();
            base.OnDestroy();
        }

        private void Stop()
        {
            _pass?.Dispose();
            _pass = null;
        }

        private IEnumerator<bool> Check()
        {
            int adopted = 0;
            int rejoined = 0;
            _points.Clear();
            var rejoin = new Dictionary<Entity, Entity>();
            using (NativeArray<Entity> buildings = _buildings.ToEntityArray(Allocator.Persistent))
            {
                for (int i = 0; i < buildings.Length; i++)
                {
                    if (_budget.Spent)
                    {
                        // nothing found may wait for the next frame: it could be gone by then
                        rejoined += Rejoin(rejoin);
                        rejoin.Clear();
                        yield return true;
                    }

                    adopted += Check(buildings[i], rejoin);
                }
            }

            rejoined += Rejoin(rejoin);
            if (adopted > 0 || rejoined > 0)
            {
                BaseGameLog.Info($"Connected to their buildings: {adopted} junction(s), {rejoined} pipe(s) or power line(s)");
            }
        }

        /// <summary>
        ///     Gives the building the junctions at its connection points, and collects in <paramref name="rejoin" />
        ///     those whose segments should end at one of its own instead.
        /// </summary>
        /// <returns>How many junctions it was given.</returns>
        private int Check(Entity building, Dictionary<Entity, Entity> rejoin)
        {
            // it can be gone since the pass began
            if (!EntityManager.HasBuffer<BuildingNet>(building) || EntityManager.HasComponent<Deleted>(building))
            {
                return 0;
            }

            Entity prefab = EntityManager.GetComponentData<PrefabRef>(building).m_Prefab;
            if (!_points.TryGetValue(prefab, out List<ConnectionPoint> points))
            {
                points = ConnectionPoints(prefab);
                _points[prefab] = points;
            }

            if (points.Count == 0)
            {
                return 0;
            }

            int adopted = 0;
            Transform transform = EntityManager.GetComponentData<Transform>(building);
            foreach (ConnectionPoint point in points)
            {
                float3 position = ObjectUtils.LocalToWorld(transform, point.Position);
                Entity own = NetRefs.OwnJunction(EntityManager, building, position, point.Net, SameSpot);
                List<Entity> nodes = NetRefs.JunctionsAt(EntityManager, position, point.Net, SameSpot, float.MaxValue);
                nodes.RemoveAll(node => node == own || rejoin.ContainsKey(node) || EntityManager.HasComponent<Owner>(node));
                if (nodes.Count == 0)
                {
                    continue;
                }

                // power lines can cross at the same spot, one above the other
                nodes.Sort((a, b) => HeightTo(a, position.y).CompareTo(HeightTo(b, position.y)));
                if (own == Entity.Null)
                {
                    Entity nearest = nodes[0];
                    if (HeightTo(nearest, position.y) > HeightDifference)
                    {
                        if (_reported.Add(nearest))
                        {
                            BaseGameLog.Info($"Junction at {EntityManager.GetComponentData<Node>(nearest).m_Position} is " +
                                             $"too far above or below a building's connection point at {position}, left alone");
                        }

                        continue;
                    }

                    if (HasOwnedSegment(nearest))
                    {
                        continue;
                    }

                    Adopt(building, nearest, point);
                    nodes.RemoveAt(0);
                    own = nearest;
                    adopted++;
                }

                float height = EntityManager.GetComponentData<Node>(own).m_Position.y;
                foreach (Entity node in nodes)
                {
                    if (HeightTo(node, height) <= DuplicateHeight)
                    {
                        rejoin[node] = own;
                    }
                }
            }

            return adopted;
        }

        /// <summary>
        ///     The ends of the pipes and power lines a building comes with, relative to it, and their type.
        /// </summary>
        private List<ConnectionPoint> ConnectionPoints(Entity prefab)
        {
            var points = new List<ConnectionPoint>();
            if (!EntityManager.HasBuffer<PrefabNet>(prefab))
            {
                return points;
            }

            DynamicBuffer<PrefabNet> nets = EntityManager.GetBuffer<PrefabNet>(prefab, true);
            for (int i = 0; i < nets.Length; i++)
            {
                Entity net = nets[i].m_Prefab;
                if (!EntityManager.HasComponent<NetData>(net) ||
                    (EntityManager.GetComponentData<NetData>(net).m_RequiredLayers & Utilities) == 0)
                {
                    continue;
                }

                Bezier4x3 curve = nets[i].m_Curve;
                bool single = math.distance(curve.a, curve.d) < 0.01f;
                points.Add(new ConnectionPoint { Position = curve.a, Net = net, Single = single });
                if (!single)
                {
                    points.Add(new ConnectionPoint { Position = curve.d, Net = net });
                }
            }

            return points;
        }

        private float HeightTo(Entity node, float height) =>
            math.abs(EntityManager.GetComponentData<Node>(node).m_Position.y - height);

        // the game doesn't link a building to a junction that already has a building's segment at it
        private bool HasOwnedSegment(Entity node)
        {
            if (!EntityManager.HasBuffer<ConnectedEdge>(node))
            {
                return false;
            }

            DynamicBuffer<ConnectedEdge> connected = EntityManager.GetBuffer<ConnectedEdge>(node, true);
            for (int i = 0; i < connected.Length; i++)
            {
                if (EntityManager.HasComponent<Owner>(connected[i].m_Edge) && !EntityManager.HasComponent<Deleted>(connected[i].m_Edge))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     Gives a junction to the building, as the game does when a player builds onto it.
        /// </summary>
        private void Adopt(Entity building, Entity node, ConnectionPoint point)
        {
            if (point.Single)
            {
                // capacity, voltage and direction come from the junction's prefab
                EntityManager.SetComponentData(node, new PrefabRef(point.Net));
                EntityManager.AddComponent<Standalone>(node);
                Set<Game.Net.Marker>(node, EntityManager.HasComponent<MarkerNetData>(point.Net));
                Set<Game.Net.LocalConnect>(node, ConnectsLocally(node, point.Net));
            }

            EntityManager.AddComponentData(node, new Owner(building));
            EntityManager.GetBuffer<BuildingNet>(building).Add(new BuildingNet(node));
            NetRefs.MarkUpdated(EntityManager, node);
            Relink(building);
        }

        private void Set<T>(Entity entity, bool wanted) where T : unmanaged, IComponentData
        {
            if (wanted)
            {
                EntityManager.AddComponent<T>(entity);
            }
            else
            {
                EntityManager.RemoveComponent<T>(entity);
            }
        }

        // the same rule as in the game's GenerateNodesSystem
        private bool ConnectsLocally(Entity node, Entity net)
        {
            if (!EntityManager.HasComponent<LocalConnectData>(net))
            {
                return false;
            }

            LocalConnectFlags flags = EntityManager.GetComponentData<LocalConnectData>(net).m_Flags;
            if ((flags & (LocalConnectFlags.ExplicitNodes | LocalConnectFlags.KeepOpen)) != LocalConnectFlags.ExplicitNodes ||
                EntityManager.HasComponent<Game.Net.LocalConnect>(node))
            {
                return true;
            }

            var touching = new HashSet<Entity>();
            StillUsed(node, new HashSet<Entity>(), touching);
            return touching.Count > 0;
        }

        /// <summary>
        ///     Has the game link the building to its junctions again. It handles those of an upgrade or extension
        ///     together with the main building's.
        /// </summary>
        private void Relink(Entity building)
        {
            NetRefs.MarkUpdated(EntityManager, building);
            while (EntityManager.HasComponent<Owner>(building))
            {
                building = EntityManager.GetComponentData<Owner>(building).m_Owner;
                if (!EntityManager.Exists(building) || !EntityManager.HasComponent<Building>(building))
                {
                    return;
                }

                NetRefs.MarkUpdated(EntityManager, building);
            }
        }

        /// <summary>
        ///     Rebuilds the segments at each of these junctions so they end at the building's own one instead.
        /// </summary>
        private int Rejoin(Dictionary<Entity, Entity> junctions)
        {
            var edges = new HashSet<Entity>();
            foreach (Entity node in junctions.Keys)
            {
                if (!EntityManager.HasBuffer<ConnectedEdge>(node))
                {
                    continue;
                }

                DynamicBuffer<ConnectedEdge> connected = EntityManager.GetBuffer<ConnectedEdge>(node, true);
                for (int i = 0; i < connected.Length; i++)
                {
                    Entity edge = connected[i].m_Edge;
                    if (EntityManager.Exists(edge) && !EntityManager.HasComponent<Deleted>(edge) &&
                        !EntityManager.HasComponent<Temp>(edge) && !EntityManager.HasComponent<Owner>(edge))
                    {
                        Edge ends = EntityManager.GetComponentData<Edge>(edge);
                        if (ends.m_Start == node || ends.m_End == node)
                        {
                            edges.Add(edge);
                        }
                    }
                }
            }

            foreach (Entity edge in edges)
            {
                Edge ends = EntityManager.GetComponentData<Edge>(edge);
                Bezier4x3 curve = EntityManager.GetComponentData<Curve>(edge).m_Bezier;
                Entity start = junctions.TryGetValue(ends.m_Start, out Entity ownStart) ? ownStart : ends.m_Start;
                Entity end = junctions.TryGetValue(ends.m_End, out Entity ownEnd) ? ownEnd : ends.m_End;
                curve.a = EntityManager.GetComponentData<Node>(start).m_Position;
                curve.d = EntityManager.GetComponentData<Node>(end).m_Position;
                using NativeArray<Entity> created = EntityManager.CreateEntity(_archetype, 1, Allocator.Temp);
                Entity definition = created[0];
                EntityManager.SetComponentData(definition, new CreationDefinition
                {
                    m_Prefab = EntityManager.GetComponentData<PrefabRef>(edge).m_Prefab,
                    m_Flags = CreationFlags.Permanent
                });
                EntityManager.SetComponentData(definition, new NetCourse
                {
                    m_Curve = curve,
                    m_Elevation = Elevation(edge),
                    m_Length = MathUtils.Length(curve),
                    m_FixedIndex = -1,
                    m_StartPosition = End(start, MathUtils.StartTangent(curve), 0f, CoursePosFlags.IsFirst),
                    m_EndPosition = End(end, MathUtils.EndTangent(curve), 1f, CoursePosFlags.IsLast)
                });
                NetRefs.Remove(EntityManager, edge);
            }

            var touching = new HashSet<Entity>();
            foreach (KeyValuePair<Entity, Entity> junction in junctions)
            {
                Relink(EntityManager.GetComponentData<Owner>(junction.Value).m_Owner);
                if (!StillUsed(junction.Key, edges, touching))
                {
                    NetRefs.Remove(EntityManager, junction.Key);
                }
            }

            foreach (Entity edge in touching)
            {
                NetRefs.MarkUpdated(EntityManager, edge);
            }

            return edges.Count;
        }

        /// <summary>
        ///     Whether a segment that isn't being rebuilt ends at this junction. Those it only touches midway are
        ///     collected in <paramref name="touching" />.
        /// </summary>
        private bool StillUsed(Entity node, HashSet<Entity> rebuilt, HashSet<Entity> touching)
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
                if (!EntityManager.Exists(edge) || EntityManager.HasComponent<Deleted>(edge) || rebuilt.Contains(edge))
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

        private float2 Elevation(Entity entity) => EntityManager.HasComponent<Game.Net.Elevation>(entity)
            ? EntityManager.GetComponentData<Game.Net.Elevation>(entity).m_Elevation
            : float2.zero;

        private CoursePos End(Entity node, float3 tangent, float delta, CoursePosFlags flags) => new CoursePos
        {
            m_Entity = node,
            m_Position = EntityManager.GetComponentData<Node>(node).m_Position,
            m_Rotation = NetUtils.GetNodeRotation(tangent),
            m_Elevation = Elevation(node),
            m_CourseDelta = delta,
            m_Flags = flags,
            m_ParentMesh = -1
        };
    }
}
