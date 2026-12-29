using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using CS2M.BaseGame.Commands;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     Converts between road entities and NetRef (position-based) descriptions.
    /// </summary>
    internal static class NetRefs
    {
        // Positions match on every client up to float noise
        private const float MatchDistanceSq = 0.25f;

        public static float[] F(float3 v) => new[] { v.x, v.y, v.z };

        public static float3 V3(float[] a) => a != null && a.Length >= 3 ? new float3(a[0], a[1], a[2]) : float3.zero;

        public static NetRef Describe(EntityManager em, Entity entity, PrefabSystem prefabSystem = null)
        {
            if (entity == Entity.Null || !em.Exists(entity))
            {
                return new NetRef { Kind = 0 };
            }

            if (em.HasComponent<Node>(entity))
            {
                return new NetRef { Kind = 1, A = F(em.GetComponentData<Node>(entity).m_Position) };
            }

            if (em.HasComponent<Edge>(entity) && em.HasComponent<Curve>(entity))
            {
                Curve curve = em.GetComponentData<Curve>(entity);
                return new NetRef { Kind = 2, A = F(curve.m_Bezier.a), B = F(curve.m_Bezier.d) };
            }

            if (prefabSystem != null && em.HasComponent<Game.Objects.Transform>(entity) && em.HasComponent<PrefabRef>(entity))
            {
                return new NetRef
                {
                    Kind = 3,
                    A = F(em.GetComponentData<Game.Objects.Transform>(entity).m_Position),
                    Prefab = PrefabLookup.Name(prefabSystem, em.GetComponentData<PrefabRef>(entity).m_Prefab)
                };
            }

            return new NetRef { Kind = 0 };
        }

        /// <summary>
        ///     Finds the local entity for a NetRef. Returns false if it should exist but wasn't found.
        ///     Looks only near the position, in the game's own search trees (the ones its tools use), so a lookup
        ///     costs about the same in a small town and a huge city. Entities created this frame are in the trees
        ///     from the next frame on; callers that wait for something to appear retry anyway.
        /// </summary>
        public static bool Resolve(EntityManager em, NetRef netRef, out Entity entity, PrefabSystem prefabSystem = null)
        {
            entity = Entity.Null;
            if (netRef == null || netRef.Kind == 0)
            {
                return true;
            }

            if (netRef.Kind < 1 || netRef.Kind > 3 || !Inbound.InMap(netRef.A) || (netRef.Kind == 2 && !Inbound.InMap(netRef.B)))
            {
                return false;
            }

            float3 a = V3(netRef.A);
            if (netRef.Kind == 3)
            {
                Entity prefab = prefabSystem != null ? PrefabLookup.Find(em, prefabSystem, netRef.Prefab) : Entity.Null;
                if (prefab == Entity.Null)
                {
                    return false;
                }

                Game.Objects.SearchSystem objects = em.World?.GetExistingSystemManaged<Game.Objects.SearchSystem>();
                if (objects == null)
                {
                    return ScanObjects(em, prefab, a, out entity);
                }

                // static objects (buildings, props, trees, stops); vehicles and creatures are in the moving tree
                NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = objects.GetStaticSearchTree(true, out JobHandle staticDeps);
                staticDeps.Complete();
                if (NearestObject(em, tree, prefab, a, out entity))
                {
                    return true;
                }

                tree = objects.GetMovingSearchTree(true, out JobHandle movingDeps);
                movingDeps.Complete();
                return NearestObject(em, tree, prefab, a, out entity);
            }

            Game.Net.SearchSystem nets = em.World?.GetExistingSystemManaged<Game.Net.SearchSystem>();
            if (nets == null)
            {
                return netRef.Kind == 1 ? ScanNodes(em, a, out entity) : ScanEdges(em, a, V3(netRef.B), out entity);
            }

            NativeQuadTree<Entity, QuadTreeBoundsXZ> netTree = nets.GetNetSearchTree(true, out JobHandle netDeps);
            netDeps.Complete();
            return netRef.Kind == 1 ? NearestNode(em, netTree, a, out entity) : NearestEdge(em, netTree, a, V3(netRef.B), out entity);
        }

        /// <summary>
        ///     Finds a building as <see cref="Resolve" /> does. A grown building is also found by its place alone:
        ///     only one fits on a plot, and its prefab changes at slightly different times when it levels up.
        /// </summary>
        public static bool ResolveBuilding(EntityManager em, NetRef netRef, out Entity entity, PrefabSystem prefabSystem)
        {
            if (Resolve(em, netRef, out entity, prefabSystem) && entity != Entity.Null)
            {
                return true;
            }

            Game.Objects.SearchSystem objects = em.World?.GetExistingSystemManaged<Game.Objects.SearchSystem>();
            if (objects == null || netRef == null || netRef.Kind != 3 || !Inbound.InMap(netRef.A))
            {
                return false;
            }

            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = objects.GetStaticSearchTree(true, out JobHandle deps);
            deps.Complete();
            return NearestObject(em, tree, Entity.Null, V3(netRef.A), out entity);
        }

        /// <summary>
        ///     Whether this is the prefab of a building that grows in a zone by itself.
        /// </summary>
        public static bool IsGrown(EntityManager em, Entity prefab) =>
            em.HasComponent<SpawnableBuildingData>(prefab) && !em.HasComponent<SignatureBuildingData>(prefab);

        // ---------- junctions ----------

        /// <summary>
        ///     Whether networks of these two types can share a junction: a water pipe can't end at a road.
        /// </summary>
        private static bool CanConnect(EntityManager em, Entity a, Entity b)
        {
            if (a == b || !em.HasComponent<NetData>(a) || !em.HasComponent<NetData>(b))
            {
                return a == b;
            }

            NetData first = em.GetComponentData<NetData>(a), second = em.GetComponentData<NetData>(b);
            return NetUtils.CanConnect(first, second);
        }

        /// <summary>
        ///     The junctions at this spot that a network of this type can use, however many there are.
        /// </summary>
        public static List<Entity> JunctionsAt(EntityManager em, float3 position, Entity netPrefab, float distance, float height)
        {
            var junctions = new List<Entity>();
            Game.Net.SearchSystem nets = em.World?.GetExistingSystemManaged<Game.Net.SearchSystem>();
            if (nets == null)
            {
                return junctions;
            }

            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = nets.GetNetSearchTree(true, out JobHandle deps);
            deps.Complete();
            NativeList<Entity> found = Near(tree, position);
            for (int i = 0; i < found.Length; i++)
            {
                if (em.HasComponent<Node>(found[i]) && Live(em, found[i]) &&
                    IsAt(em, found[i], position, netPrefab, distance, height) && !junctions.Contains(found[i]))
                {
                    junctions.Add(found[i]);
                }
            }

            found.Dispose();
            return junctions;
        }

        /// <summary>
        ///     The building's own junction for this type of network nearest to this spot, or none.
        /// </summary>
        public static Entity OwnJunction(EntityManager em, Entity building, float3 position, Entity netPrefab, float distance)
        {
            Entity nearest = Entity.Null;
            if (!em.HasBuffer<Game.Net.SubNet>(building))
            {
                return nearest;
            }

            float best = float.MaxValue;
            DynamicBuffer<Game.Net.SubNet> own = em.GetBuffer<Game.Net.SubNet>(building, true);
            for (int i = 0; i < own.Length; i++)
            {
                Entity node = own[i].m_SubNet;
                if (!em.HasComponent<Node>(node) || !Live(em, node) ||
                    !IsAt(em, node, position, netPrefab, distance, float.MaxValue))
                {
                    continue;
                }

                float square = math.distancesq(em.GetComponentData<Node>(node).m_Position, position);
                if (square < best)
                {
                    best = square;
                    nearest = node;
                }
            }

            return nearest;
        }

        private static bool IsAt(EntityManager em, Entity node, float3 position, Entity netPrefab, float distance, float height)
        {
            float3 at = em.GetComponentData<Node>(node).m_Position;
            return math.distance(at.xz, position.xz) <= distance && math.abs(at.y - position.y) <= height &&
                   em.HasComponent<PrefabRef>(node) && CanConnect(em, em.GetComponentData<PrefabRef>(node).m_Prefab, netPrefab);
        }

        /// <summary>
        ///     The junction a network of this type should end at, or none if it needs a new one. The building it was
        ///     connected to in the other game comes first; then a junction at the same position.
        /// </summary>
        public static Entity FindJunction(EntityManager em, float3 position, Entity netPrefab, Entity building = default)
        {
            Entity own = building != Entity.Null ? OwnJunction(em, building, position, netPrefab, 2f) : Entity.Null;
            if (own != Entity.Null)
            {
                return own;
            }

            float best = MatchDistanceSq;
            Entity nearest = Entity.Null;
            foreach (Entity node in JunctionsAt(em, position, netPrefab, math.sqrt(MatchDistanceSq), math.sqrt(MatchDistanceSq)))
            {
                float square = math.distancesq(em.GetComponentData<Node>(node).m_Position, position);
                if (square < best)
                {
                    best = square;
                    nearest = node;
                }
            }

            return nearest;
        }

        /// <summary>
        ///     The segment nearest to something beside it, of a network that can connect to the given type. Buildings'
        ///     own segments don't count.
        /// </summary>
        public static Entity SegmentBeside(EntityManager em, float3 position, Entity netPrefab, float distance, out float curvePosition)
        {
            curvePosition = 0f;
            Entity nearest = Entity.Null;
            Game.Net.SearchSystem nets = em.World?.GetExistingSystemManaged<Game.Net.SearchSystem>();
            if (nets == null)
            {
                return nearest;
            }

            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = nets.GetNetSearchTree(true, out JobHandle deps);
            deps.Complete();
            NativeList<Entity> found = Near(tree, position);
            for (int i = 0; i < found.Length; i++)
            {
                if (!em.HasComponent<Edge>(found[i]) || !em.HasComponent<Curve>(found[i]) || !Live(em, found[i]) ||
                    em.HasComponent<Owner>(found[i]) || !em.HasComponent<PrefabRef>(found[i]) ||
                    !CanConnect(em, em.GetComponentData<PrefabRef>(found[i]).m_Prefab, netPrefab))
                {
                    continue;
                }

                float away = MathUtils.Distance(em.GetComponentData<Curve>(found[i]).m_Bezier, position, out float at);
                if (away <= distance)
                {
                    distance = away;
                    nearest = found[i];
                    curvePosition = at;
                }
            }

            found.Dispose();
            return nearest;
        }

        /// <summary>
        ///     Marks something for removal because of another player or a repair, never because of this player:
        ///     NetDiffCaptureSystem would otherwise send a removed segment or junction as their work, and
        ///     BuildingSettingsSyncSystem a building whose info panel is open. Each clears its own set, because they
        ///     run at different times in the frame.
        /// </summary>
        public static void Remove(EntityManager em, Entity entity)
        {
            Systems.NetDiffCaptureSystem.Received.Add(entity);
            Systems.BuildingSettingsSyncSystem.Received.Add(entity);
            em.AddComponent<Deleted>(entity);
        }

        public static void MarkUpdated(EntityManager em, Entity entity)
        {
            if (!em.HasComponent<Updated>(entity))
            {
                em.AddComponent<Updated>(entity);
            }
        }

        /// <summary>
        ///     Lets the game rebuild what the removed segments and junctions leave behind: the junctions at their ends,
        ///     and segments a removed junction only touched.
        /// </summary>
        public static void UpdateAround(EntityManager em, HashSet<Entity> removed)
        {
            var around = new HashSet<Entity>();
            foreach (Entity entity in removed)
            {
                if (em.HasComponent<Edge>(entity))
                {
                    Edge edge = em.GetComponentData<Edge>(entity);
                    around.Add(edge.m_Start);
                    around.Add(edge.m_End);
                }
                else if (em.HasBuffer<ConnectedEdge>(entity))
                {
                    foreach (ConnectedEdge connected in em.GetBuffer<ConnectedEdge>(entity, true))
                    {
                        around.Add(connected.m_Edge);
                    }
                }
            }

            around.ExceptWith(removed);
            foreach (Entity entity in around)
            {
                if (em.Exists(entity) && !em.HasComponent<Deleted>(entity))
                {
                    MarkUpdated(em, entity);
                }
            }
        }

        // ---------- search tree lookups ----------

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

        private static NativeList<Entity> Near(NativeQuadTree<Entity, QuadTreeBoundsXZ> tree, float3 position)
        {
            float radius = math.sqrt(MatchDistanceSq);
            var collector = new Collector
            {
                Bounds = new Bounds2(position.xz - radius, position.xz + radius),
                Found = new NativeList<Entity>(16, Allocator.Temp)
            };
            tree.Iterate(ref collector);
            return collector.Found;
        }

        private static bool Live(EntityManager em, Entity entity) =>
            em.Exists(entity) && !em.HasComponent<Temp>(entity) && !em.HasComponent<Deleted>(entity);

        // Entity.Null as the prefab: any grown building
        private static bool NearestObject(EntityManager em, NativeQuadTree<Entity, QuadTreeBoundsXZ> tree, Entity prefab, float3 a, out Entity entity)
        {
            entity = Entity.Null;
            float best = MatchDistanceSq;
            NativeList<Entity> found = Near(tree, a);
            try
            {
                for (int i = 0; i < found.Length; i++)
                {
                    Entity candidate = found[i];
                    if (!Live(em, candidate) || !em.HasComponent<PrefabRef>(candidate) ||
                        !em.HasComponent<Game.Objects.Transform>(candidate) ||
                        !Fits(em, em.GetComponentData<PrefabRef>(candidate).m_Prefab, prefab))
                    {
                        continue;
                    }

                    float distance = math.distancesq(em.GetComponentData<Game.Objects.Transform>(candidate).m_Position, a);
                    if (distance < best)
                    {
                        best = distance;
                        entity = candidate;
                    }
                }
            }
            finally
            {
                found.Dispose();
            }

            return entity != Entity.Null;
        }

        private static bool Fits(EntityManager em, Entity candidate, Entity wanted) =>
            wanted == Entity.Null ? IsGrown(em, candidate) : candidate == wanted;

        private static bool NearestNode(EntityManager em, NativeQuadTree<Entity, QuadTreeBoundsXZ> tree, float3 a, out Entity entity)
        {
            entity = Entity.Null;
            float best = MatchDistanceSq;
            NativeList<Entity> found = Near(tree, a);
            try
            {
                for (int i = 0; i < found.Length; i++)
                {
                    Entity candidate = found[i];
                    if (!em.HasComponent<Node>(candidate) || !Live(em, candidate))
                    {
                        continue;
                    }

                    float distance = math.distancesq(em.GetComponentData<Node>(candidate).m_Position, a);
                    if (distance < best)
                    {
                        best = distance;
                        entity = candidate;
                    }
                }
            }
            finally
            {
                found.Dispose();
            }

            return entity != Entity.Null;
        }

        private static bool NearestEdge(EntityManager em, NativeQuadTree<Entity, QuadTreeBoundsXZ> tree, float3 a, float3 b, out Entity entity)
        {
            entity = Entity.Null;
            float best = float.MaxValue;
            NativeList<Entity> found = Near(tree, a);
            try
            {
                for (int i = 0; i < found.Length; i++)
                {
                    Entity candidate = found[i];
                    if (!em.HasComponent<Edge>(candidate) || !em.HasComponent<Curve>(candidate) || !Live(em, candidate))
                    {
                        continue;
                    }

                    Curve curve = em.GetComponentData<Curve>(candidate);
                    if (EdgeDistance(curve, a, b, out float distance) && distance < best)
                    {
                        best = distance;
                        entity = candidate;
                    }
                }
            }
            finally
            {
                found.Dispose();
            }

            return entity != Entity.Null;
        }

        private static bool EdgeDistance(Curve curve, float3 a, float3 b, out float distance)
        {
            float3 ca = curve.m_Bezier.a;
            float3 cd = curve.m_Bezier.d;
            float forward = math.max(math.distancesq(ca, a), math.distancesq(cd, b));
            float backward = math.max(math.distancesq(ca, b), math.distancesq(cd, a));
            distance = math.min(forward, backward);
            return distance < MatchDistanceSq;
        }

        // ---------- full scans, only if the search systems aren't there ----------

        private static bool ScanObjects(EntityManager em, Entity prefab, float3 a, out Entity entity)
        {
            entity = Entity.Null;
            using (EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
                   {
                       All = new[] { ComponentType.ReadOnly<Game.Objects.Transform>(), ComponentType.ReadOnly<PrefabRef>() },
                       None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
                   }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Game.Objects.Transform> transforms = query.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = query.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    if (prefabs[i].m_Prefab == prefab && math.distancesq(transforms[i].m_Position, a) < MatchDistanceSq)
                    {
                        entity = entities[i];
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool ScanNodes(EntityManager em, float3 a, out Entity entity)
        {
            entity = Entity.Null;
            using (EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
                   {
                       All = new[] { ComponentType.ReadOnly<Node>() },
                       None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
                   }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Node> nodes = query.ToComponentDataArray<Node>(Allocator.Temp))
            {
                for (int i = 0; i < nodes.Length; i++)
                {
                    if (math.distancesq(nodes[i].m_Position, a) < MatchDistanceSq)
                    {
                        entity = entities[i];
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool ScanEdges(EntityManager em, float3 a, float3 b, out Entity entity)
        {
            entity = Entity.Null;
            using (EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
                   {
                       All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>() },
                       None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
                   }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Curve> curves = query.ToComponentDataArray<Curve>(Allocator.Temp))
            {
                for (int i = 0; i < curves.Length; i++)
                {
                    if (EdgeDistance(curves[i], a, b, out _))
                    {
                        entity = entities[i];
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
