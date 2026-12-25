using System;
using System.Collections.Generic;
using System.Linq;
using CS2M.API;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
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

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Finds out when a joiner's city has drifted from the host's. The host sends a fingerprint of its city
    ///     every few seconds; joiners compare it with their own (<see cref="DriftTracker" />) and tell the host
    ///     when they have drifted. Nothing is repaired here: the player decides when to resync.
    ///     Covers roads and other networks, buildings, districts and other drawn areas, and transport lines.
    ///     Not covered: zoning, terrain, water, trees and props, road upgrades that keep the road type, and
    ///     what belongs to a building (its upgrades, own roads and areas).
    /// </summary>
    public partial class DesyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<FingerprintCommand> Fingerprints = new InboundQueue<FingerprintCommand>("DesyncSystem", 4, 4);
        public static readonly InboundQueue<DesyncReportCommand> Reports = new InboundQueue<DesyncReportCommand>("DesyncSystem reports", 256, 16);

        private const float SendInterval = 20f;

        // host: least time between two chat notices about the same player
        private const float NoticeInterval = 60f;

        // when to compare after a fingerprint arrives: edits may still be waiting to be applied here
        private static readonly float[] SampleTimes = { 0.25f, 0.75f, 1.5f, 3f };

        /// <summary>Joiner: confirmed differences by <see cref="FingerprintKind" />, all 0 while in sync.</summary>
        public static int[] Drift { get; private set; } = new int[CityFingerprint.Kinds];

        /// <summary>Goes up whenever <see cref="Drift" /> or a player's drifted state changes.</summary>
        public static int Version { get; private set; }

        // host: the players whose city has drifted
        private static readonly HashSet<int> DriftedPlayers = new HashSet<int>();

        private readonly DriftTracker _tracker = new DriftTracker();
        private readonly Dictionary<Entity, int> _buildingBuckets = new Dictionary<Entity, int>();
        private readonly Dictionary<int, float> _lastNotice = new Dictionary<int, float>();

        private PrefabSystem _prefabSystem;
        private EntityQuery _networks;
        private EntityQuery _buildings;
        private EntityQuery _areas;
        private EntityQuery _lines;

        private float _lastSend;
        private float _compareStart;
        private int _samples;
        // kept through a resync, so the host hears that it helped
        private bool _reported;
        private bool _inSession;

        /// <summary>Host: whether this player's city has drifted.</summary>
        public static bool HasDrifted(int playerId) => DriftedPlayers.Contains(playerId);

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            // parts of a building have an Owner and follow from the building itself
            _networks = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>() }
            });
            _buildings = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<ObjectTransform>(), ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>() }
            });
            _areas = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Area>(), ComponentType.ReadOnly<AreaNode>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Owner>(),
                    ComponentType.ReadOnly<MapTile>()
                }
            });
            _lines = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<RouteWaypoint>(),
                    ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<RouteColor>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
        }

        protected override void OnUpdate()
        {
            try
            {
                switch (Command.CurrentRole)
                {
                    case MultiplayerRole.Server:
                        _inSession = true;
                        UpdateHost();
                        break;
                    case MultiplayerRole.Client:
                        _inSession = true;
                        UpdateJoiner();
                        break;
                    default:
                        Reset();
                        break;
                }
            }
            catch (Exception e)
            {
                Inbound.Failed(nameof(DesyncSystem), e);
            }
        }

        /// <summary>
        ///     Not in a session, or the city is being downloaded again: what was found so far no longer holds.
        /// </summary>
        private void Reset()
        {
            Fingerprints.Clear();
            Reports.Clear();
            if (!_inSession)
            {
                return;
            }

            _inSession = false;
            _tracker.Reset();
            _buildingBuckets.Clear();
            _lastNotice.Clear();
            if (DriftedPlayers.Count > 0)
            {
                DriftedPlayers.Clear();
                Version++;
            }

            SetDrift(_tracker.Drift);
        }

        // ---------- host ----------

        private void UpdateHost()
        {
            while (Reports.TryDequeue(out DesyncReportCommand report))
            {
                ReceiveReport(report);
            }

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _lastSend < SendInterval)
            {
                return;
            }

            _lastSend = now;
            CityFingerprint fingerprint = Take();
            Command.SendToClients?.Invoke(new FingerprintCommand
            {
                Counts = fingerprint.Counts, SumX = fingerprint.SumX, SumZ = fingerprint.SumZ
            });
        }

        private void ReceiveReport(DesyncReportCommand report)
        {
            int player = report.SenderId;
            bool drifted = report.Differences.Any(d => d > 0);
            if (!(drifted ? DriftedPlayers.Add(player) : DriftedPlayers.Remove(player)))
            {
                return;
            }

            Version++;
            BaseGameLog.Info($"Player {player}: {(drifted ? "city has drifted" : "city matches again")} ({Describe(report.Differences)})");
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (drifted && (!_lastNotice.TryGetValue(player, out float last) || now - last >= NoticeInterval))
            {
                _lastNotice[player] = now;
                Chat.Instance?.PrintGameMessage($"{report.Username}'s city no longer matches yours. A resync fixes it.");
            }
        }

        // ---------- joiner ----------

        private void UpdateJoiner()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!_tracker.Comparing)
            {
                // after a stall several can arrive together; they count as one
                FingerprintCommand newest = null;
                while (Fingerprints.TryDequeue(out FingerprintCommand command))
                {
                    newest = command;
                }

                if (newest == null)
                {
                    return;
                }

                _tracker.Begin(new CityFingerprint(newest.Counts, newest.SumX, newest.SumZ));
                _compareStart = now;
                _samples = 0;
                return;
            }

            if (now - _compareStart < SampleTimes[_samples])
            {
                return;
            }

            _samples++;
            if (!_tracker.Sample(Take()) && _samples < SampleTimes.Length)
            {
                return;
            }

            _tracker.End();
            SetDrift(_tracker.Drift);
            bool drifted = Drift.Any(d => d > 0);
            if (drifted != _reported)
            {
                _reported = drifted;
                Command.SendToServer?.Invoke(new DesyncReportCommand { Differences = Drift });
            }
        }

        private static void SetDrift(int[] drift)
        {
            if (Drift.SequenceEqual(drift))
            {
                return;
            }

            Drift = drift;
            Version++;
            BaseGameLog.Info($"Differences from the host's city: {Describe(drift)}");
        }

        private static string Describe(int[] differences) =>
            string.Join(", ", differences.Select((d, kind) => $"{(FingerprintKind)kind} {d}"));

        // ---------- fingerprint ----------

        private CityFingerprint Take()
        {
            var fingerprint = new CityFingerprint();
            using (NativeArray<Curve> curves = _networks.ToComponentDataArray<Curve>(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = _networks.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                var buckets = new Dictionary<Entity, int>();
                for (int i = 0; i < curves.Length; i++)
                {
                    // the middle of both ends, which is the same whichever way the segment runs
                    float3 middle = (curves[i].m_Bezier.a + curves[i].m_Bezier.d) * 0.5f;
                    fingerprint.Add(Bucket(buckets, FingerprintKind.Networks, prefabs[i].m_Prefab), middle.x, middle.z);
                }
            }

            using (NativeArray<ObjectTransform> transforms = _buildings.ToComponentDataArray<ObjectTransform>(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = _buildings.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                for (int i = 0; i < transforms.Length; i++)
                {
                    float3 position = transforms[i].m_Position;
                    fingerprint.Add(BuildingBucket(prefabs[i].m_Prefab), position.x, position.z);
                }
            }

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

                    fingerprint.Add(Bucket(buckets, FingerprintKind.Areas, prefabs[i].m_Prefab), middle.x, middle.z);
                }
            }

            using (NativeArray<PrefabRef> prefabs = _lines.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                var buckets = new Dictionary<Entity, int>();
                for (int i = 0; i < prefabs.Length; i++)
                {
                    fingerprint.Add(Bucket(buckets, FingerprintKind.Lines, prefabs[i].m_Prefab), 0f, 0f);
                }
            }

            return fingerprint;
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

            if (EntityManager.HasComponent<SpawnableBuildingData>(prefab) && !EntityManager.HasComponent<SignatureBuildingData>(prefab))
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
