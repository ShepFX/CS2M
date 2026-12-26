using System;
using System.Collections.Generic;
using System.Linq;
using CS2M.API;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Prefabs;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Finds out when a joiner's city has drifted from the host's. The host sends a fingerprint of its city
    ///     every few seconds; joiners compare it with their own (<see cref="DriftTracker" />) and tell the host
    ///     when they have drifted. <see cref="CityRepairSystem" /> first tries to put right only what differs. When
    ///     that doesn't help, the player decides when to resync the whole city.
    ///     Covers roads and other networks, buildings, districts and other drawn areas, and transport lines.
    ///     Not covered: zoning, terrain, water, trees and props, road upgrades that keep the road type, and
    ///     what belongs to a building (its upgrades, own roads and areas).
    /// </summary>
    public partial class DesyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<FingerprintCommand> Fingerprints = new InboundQueue<FingerprintCommand>("DesyncSystem", 4, 4);
        public static readonly InboundQueue<DesyncReportCommand> Reports = new InboundQueue<DesyncReportCommand>("DesyncSystem reports", 256, 16);

        private const float SendInterval = 20f;

        // how often to repair before leaving it to a resync
        private const int MaxRepairs = 2;

        // host: least time between two chat notices about the same player
        private const float NoticeInterval = 60f;

        // when to compare after a fingerprint arrives: edits may still be waiting to be applied here
        private static readonly float[] SampleTimes = { 0.5f, 3f };

        /// <summary>Joiner: confirmed differences by <see cref="FingerprintKind" />, all 0 while in sync.</summary>
        public static int[] Drift { get; private set; } = new int[CityFingerprint.Kinds];

        /// <summary>Goes up whenever <see cref="Drift" /> or a player's drifted state changes.</summary>
        public static int Version { get; private set; }

        // host: the players whose city has drifted
        private static readonly HashSet<int> DriftedPlayers = new HashSet<int>();

        private readonly DriftTracker _tracker = new DriftTracker();
        private readonly Dictionary<int, float> _lastNotice = new Dictionary<int, float>();

        private PrefabSystem _prefabSystem;
        private CityItems _items;
        private CityFingerprint _taking;
        private int _takingStep;
        private int _repairs;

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
            _items = new CityItems(EntityManager, _prefabSystem);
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
            _items.Forget();
            _taking = null;
            _takingStep = 0;
            _repairs = 0;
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
            if (now - _lastSend < SendInterval || !Take(out CityFingerprint fingerprint))
            {
                return;
            }

            _lastSend = now;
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
            if (CityRepairSystem.Working)
            {
                Fingerprints.Clear();
                return;
            }

            if (CityRepairSystem.TakeResult(out bool repaired))
            {
                if (repaired)
                {
                    // the next fingerprints show whether it helped
                    _tracker.Reset();
                }
                else
                {
                    _repairs = MaxRepairs;
                    Publish();
                }
            }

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

            if (now - _compareStart < SampleTimes[_samples] || !Take(out CityFingerprint sample))
            {
                return;
            }

            _samples++;
            if (!_tracker.Sample(sample) && _samples < SampleTimes.Length)
            {
                return;
            }

            _tracker.End();
            if (!_tracker.Drift.Any(d => d > 0))
            {
                _repairs = 0;
            }
            else if (_repairs < MaxRepairs)
            {
                _repairs++;
                BaseGameLog.Info($"Repairing differences from the host's city: {Describe(_tracker.Drift)}");
                CityRepairSystem.Start(_tracker.DriftedBuckets());
                return;
            }

            Publish();
        }

        private void Publish()
        {
            SetDrift(_tracker.Drift);
            bool drifted = Drift.Any(d => d > 0);
            if (drifted != _reported)
            {
                _reported = drifted;
                Command.SendToServer?.Invoke(new DesyncReportCommand { Differences = Drift });
            }
        }

        /// <summary>
        ///     Counts the city, one kind per frame. True in the frame it is complete.
        /// </summary>
        private bool Take(out CityFingerprint fingerprint)
        {
            fingerprint = _taking ??= new CityFingerprint();
            if (!_items.Take(fingerprint, _takingStep++))
            {
                return false;
            }

            _taking = null;
            _takingStep = 0;
            return true;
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
    }
}
