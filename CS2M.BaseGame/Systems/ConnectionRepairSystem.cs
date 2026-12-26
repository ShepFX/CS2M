using System.Collections.Generic;
using Colossal.Mathematics;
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
    ///     repairs what was left like that in the city.
    /// </summary>
    public partial class ConnectionRepairSystem : GameSystemBase
    {
        private const float Delay = 1f;
        private const float SameSpot = 0.5f;

        // the ground, and with it the connection point, can be a little higher or lower in another game
        private const float HeightDifference = 5f;

        private const Layer Utilities = Layer.WaterPipe | Layer.SewagePipe | Layer.PowerlineLow | Layer.PowerlineHigh;

        private static float _due = float.MaxValue;

        private EntityQuery _buildings;
        private EntityArchetype _archetype;
        private bool _inSession;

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
                    ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<BuildingNet>()
                },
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
                return;
            }

            if (!_inSession)
            {
                _inSession = true;
                CheckSoon();
            }

            if (UnityEngine.Time.realtimeSinceStartup < _due)
            {
                return;
            }

            _due = float.MaxValue;
            try
            {
                Check();
            }
            catch (System.Exception e)
            {
                Inbound.Failed(nameof(ConnectionRepairSystem), e);
            }
        }

        private void Check()
        {
            int adopted = 0;
            var rejoin = new Dictionary<Entity, Entity>();
            using (NativeArray<Entity> buildings = _buildings.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity building in buildings)
                {
                    Entity prefab = EntityManager.GetComponentData<PrefabRef>(building).m_Prefab;
                    if (!EntityManager.HasBuffer<PrefabNet>(prefab))
                    {
                        continue;
                    }

                    Transform transform = EntityManager.GetComponentData<Transform>(building);
                    foreach (KeyValuePair<float3, Entity> point in ConnectionPoints(prefab))
                    {
                        float3 position = ObjectUtils.LocalToWorld(transform, point.Key);
                        Entity own = NetRefs.OwnJunction(EntityManager, building, position, point.Value, SameSpot);
                        foreach (Entity node in NetRefs.JunctionsAt(EntityManager, position, point.Value, SameSpot, HeightDifference))
                        {
                            if (node == own || EntityManager.HasComponent<Owner>(node))
                            {
                                continue;
                            }

                            if (own == Entity.Null)
                            {
                                Adopt(building, node);
                                own = node;
                                adopted++;
                            }
                            else
                            {
                                rejoin[node] = own;
                            }
                        }
                    }
                }
            }

            int rejoined = Rejoin(rejoin);
            if (adopted > 0 || rejoined > 0)
            {
                BaseGameLog.Info($"Connected to their buildings: {adopted} junction(s), {rejoined} pipe(s) or power line(s)");
            }
        }

        /// <summary>
        ///     The ends of the pipes and power lines a building comes with, relative to it, and their type.
        /// </summary>
        private List<KeyValuePair<float3, Entity>> ConnectionPoints(Entity prefab)
        {
            var points = new List<KeyValuePair<float3, Entity>>();
            DynamicBuffer<PrefabNet> nets = EntityManager.GetBuffer<PrefabNet>(prefab, true);
            for (int i = 0; i < nets.Length; i++)
            {
                Entity net = nets[i].m_Prefab;
                if (!EntityManager.HasComponent<NetData>(net) ||
                    (EntityManager.GetComponentData<NetData>(net).m_RequiredLayers & Utilities) == 0)
                {
                    continue;
                }

                points.Add(new KeyValuePair<float3, Entity>(nets[i].m_Curve.a, net));
                if (math.distance(nets[i].m_Curve.a, nets[i].m_Curve.d) > SameSpot)
                {
                    points.Add(new KeyValuePair<float3, Entity>(nets[i].m_Curve.d, net));
                }
            }

            return points;
        }

        /// <summary>
        ///     Gives a junction to the building, as the game does when a player builds onto it.
        /// </summary>
        private void Adopt(Entity building, Entity node)
        {
            EntityManager.AddComponentData(node, new Owner(building));
            EntityManager.GetBuffer<BuildingNet>(building).Add(new BuildingNet(node));
            NetRefs.MarkUpdated(EntityManager, node);
            NetRefs.MarkUpdated(EntityManager, building);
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
                EntityManager.AddComponent<Deleted>(edge);
            }

            foreach (Entity node in junctions.Keys)
            {
                if (!StillUsed(node, edges))
                {
                    EntityManager.AddComponent<Deleted>(node);
                }
            }

            return edges.Count;
        }

        private bool StillUsed(Entity node, HashSet<Entity> rebuilt)
        {
            if (!EntityManager.HasBuffer<ConnectedEdge>(node))
            {
                return false;
            }

            DynamicBuffer<ConnectedEdge> connected = EntityManager.GetBuffer<ConnectedEdge>(node, true);
            for (int i = 0; i < connected.Length; i++)
            {
                if (EntityManager.Exists(connected[i].m_Edge) && !rebuilt.Contains(connected[i].m_Edge))
                {
                    return true;
                }
            }

            return false;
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
