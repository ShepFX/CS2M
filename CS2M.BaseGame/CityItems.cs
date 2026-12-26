using System.Collections.Generic;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;
using ObjectTransform = Game.Objects.Transform;
using RouteColor = Game.Routes.Color;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     Reads from the city what two games compare: as a <see cref="CityFingerprint" />, or item by item for some
    ///     of its buckets.
    /// </summary>
    internal sealed class CityItems
    {
        private readonly EntityManager EntityManager;
        private readonly PrefabSystem _prefabSystem;
        private readonly EntityQuery _networks;
        private readonly EntityQuery _buildings;
        private readonly EntityQuery _areas;
        private readonly EntityQuery _lines;
        private readonly Dictionary<Entity, int> _buildingBuckets = new Dictionary<Entity, int>();

        public CityItems(EntityManager entityManager, PrefabSystem prefabSystem)
        {
            EntityManager = entityManager;
            _prefabSystem = prefabSystem;
            // parts of a building have an Owner and follow from the building itself
            _networks = entityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>() }
            });
            _buildings = entityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<ObjectTransform>(), ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>() }
            });
            _areas = entityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Area>(), ComponentType.ReadOnly<AreaNode>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>(),
                    ComponentType.ReadOnly<MapTile>()
                }
            });
            _lines = entityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<RouteWaypoint>(),
                    ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<RouteColor>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
        }

        /// <summary>Between sessions: the prefabs can change.</summary>
        public void Forget() => _buildingBuckets.Clear();

        /// <summary>
        ///     Adds one kind of things to the fingerprint, from step 0 on. True after the last one.
        /// </summary>
        public bool Take(CityFingerprint fingerprint, int step)
        {
            switch (step)
            {
                case 0:
                    Networks((entity, prefab, bucket, middle, size) => fingerprint.Add(bucket, middle.x, middle.z));
                    return false;
                case 1:
                    Buildings((entity, prefab, bucket, middle, size) => fingerprint.Add(bucket, middle.x, middle.z));
                    return false;
                default:
                    Areas((entity, prefab, bucket, middle, size) => fingerprint.Add(bucket, middle.x, middle.z));
                    using (NativeArray<PrefabRef> prefabs = _lines.ToComponentDataArray<PrefabRef>(Allocator.Temp))
                    {
                        var buckets = new Dictionary<Entity, int>();
                        for (int i = 0; i < prefabs.Length; i++)
                        {
                            fingerprint.Add(Bucket(buckets, FingerprintKind.Lines, prefabs[i].m_Prefab), 0f, 0f);
                        }
                    }

                    return true;
            }
        }

        /// <summary>
        ///     Everything in these buckets except transport lines, and the entity of each.
        /// </summary>
        public void List(HashSet<int> buckets, List<CityItem> items, List<Entity> entities)
        {
            void Add(Entity entity, Entity prefab, int bucket, float3 middle, float size)
            {
                if (!buckets.Contains(bucket))
                {
                    return;
                }

                // a grown building's prefab changes with its level, at slightly different times in each game
                bool grown = CityFingerprint.KindOf(bucket) == FingerprintKind.GrownBuildings;
                items.Add(new CityItem
                {
                    Name = grown ? "" : PrefabLookup.Name(_prefabSystem, prefab) ?? "", X = middle.x, Z = middle.z, Size = size,
                    Height = CityFingerprint.KindOf(bucket) == FingerprintKind.Networks ? middle.y : 0f
                });
                entities.Add(entity);
            }

            var kinds = new HashSet<FingerprintKind>();
            foreach (int bucket in buckets)
            {
                kinds.Add(CityFingerprint.KindOf(bucket));
            }

            if (kinds.Contains(FingerprintKind.Networks))
            {
                Networks(Add);
            }

            if (kinds.Contains(FingerprintKind.PlacedBuildings) || kinds.Contains(FingerprintKind.GrownBuildings))
            {
                Buildings(Add);
            }

            if (kinds.Contains(FingerprintKind.Areas))
            {
                Areas(Add);
            }
        }

        private delegate void Item(Entity entity, Entity prefab, int bucket, float3 middle, float size);

        private void Networks(Item add)
        {
            using (NativeArray<Entity> entities = _networks.ToEntityArray(Allocator.Temp))
            using (NativeArray<Curve> curves = _networks.ToComponentDataArray<Curve>(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = _networks.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                var buckets = new Dictionary<Entity, int>();
                for (int i = 0; i < curves.Length; i++)
                {
                    // the middle of both ends, which is the same whichever way the segment runs
                    float3 a = curves[i].m_Bezier.a, d = curves[i].m_Bezier.d;
                    Entity prefab = prefabs[i].m_Prefab;
                    add(entities[i], prefab, Bucket(buckets, FingerprintKind.Networks, prefab), (a + d) * 0.5f, math.distance(a.xz, d.xz));
                }
            }
        }

        private void Buildings(Item add)
        {
            using (NativeArray<Entity> entities = _buildings.ToEntityArray(Allocator.Temp))
            using (NativeArray<ObjectTransform> transforms = _buildings.ToComponentDataArray<ObjectTransform>(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = _buildings.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                for (int i = 0; i < transforms.Length; i++)
                {
                    add(entities[i], prefabs[i].m_Prefab, BuildingBucket(prefabs[i].m_Prefab), transforms[i].m_Position, 0f);
                }
            }
        }

        private void Areas(Item add)
        {
            using (NativeArray<Entity> entities = _areas.ToEntityArray(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = _areas.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                var buckets = new Dictionary<Entity, int>();
                for (int i = 0; i < entities.Length; i++)
                {
                    DynamicBuffer<AreaNode> nodes = EntityManager.GetBuffer<AreaNode>(entities[i], true);
                    float3 middle = default;
                    for (int n = 0; n < nodes.Length; n++)
                    {
                        middle += nodes[n].m_Position / nodes.Length;
                    }

                    add(entities[i], prefabs[i].m_Prefab, Bucket(buckets, FingerprintKind.Areas, prefabs[i].m_Prefab), middle, 0f);
                }
            }
        }

        private int Bucket(Dictionary<Entity, int> known, FingerprintKind kind, Entity prefab)
        {
            if (!known.TryGetValue(prefab, out int bucket))
            {
                bucket = CityFingerprint.Bucket(kind, PrefabLookup.Name(_prefabSystem, prefab));
                known[prefab] = bucket;
            }

            return bucket;
        }

        private int BuildingBucket(Entity prefab)
        {
            if (_buildingBuckets.TryGetValue(prefab, out int bucket))
            {
                return bucket;
            }

            if (NetRefs.IsGrown(EntityManager, prefab))
            {
                // by zone type: a building changes its prefab when it levels up, at slightly different times in each game
                Entity zone = EntityManager.GetComponentData<SpawnableBuildingData>(prefab).m_ZonePrefab;
                bucket = CityFingerprint.Bucket(FingerprintKind.GrownBuildings, PrefabLookup.Name(_prefabSystem, zone));
            }
            else
            {
                bucket = CityFingerprint.Bucket(FingerprintKind.PlacedBuildings, PrefabLookup.Name(_prefabSystem, prefab));
            }

            _buildingBuckets[prefab] = bucket;
            return bucket;
        }
    }
}
