using System;
using System.Collections.Generic;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     What a fingerprint counts separately. The values are sent, so only add new ones at the end.
    /// </summary>
    public enum FingerprintKind
    {
        Networks = 0,
        PlacedBuildings = 1,
        GrownBuildings = 2,
        Areas = 3,
        Lines = 4
    }

    /// <summary>
    ///     A small summary of a city that two games can compare: how many things there are and the sum of their
    ///     positions, in buckets chosen by kind and name. A missing, extra or replaced thing changes a count; a
    ///     moved one changes a sum. Comparing sums allows for the small position differences rebuilding a thing
    ///     causes, which a hash of the positions wouldn't.
    ///     No game types here, so it can be tested without the game.
    /// </summary>
    public sealed class CityFingerprint
    {
        public const int Kinds = 5;
        public const int BucketsPerKind = 64;
        public const int Size = Kinds * BucketsPerKind;

        // in centimetres: a fixed part, and a part for each thing in the bucket
        private const long FixedTolerance = 50;
        private const double TolerancePerItem = 0.5;

        public readonly int[] Counts;
        public readonly long[] SumX;
        public readonly long[] SumZ;

        public CityFingerprint() : this(new int[Size], new long[Size], new long[Size])
        {
        }

        public CityFingerprint(int[] counts, long[] sumX, long[] sumZ)
        {
            if (!IsValid(counts, sumX, sumZ))
            {
                throw new ArgumentException("Not a city fingerprint");
            }

            Counts = counts;
            SumX = sumX;
            SumZ = sumZ;
        }

        public static bool IsValid(int[] counts, long[] sumX, long[] sumZ) =>
            counts != null && counts.Length == Size && Array.TrueForAll(counts, c => c >= 0) &&
            sumX != null && sumX.Length == Size && sumZ != null && sumZ.Length == Size;

        /// <summary>
        ///     The bucket for a kind and name. The same in every game, unlike string.GetHashCode.
        /// </summary>
        public static int Bucket(FingerprintKind kind, string name)
        {
            uint hash = 2166136261;
            foreach (char c in name ?? "")
            {
                hash = unchecked((hash ^ c) * 16777619);
            }

            return (int)kind * BucketsPerKind + (int)(hash % BucketsPerKind);
        }

        public static FingerprintKind KindOf(int bucket) => (FingerprintKind)(bucket / BucketsPerKind);

        public void Add(int bucket, float x, float z)
        {
            Counts[bucket]++;
            SumX[bucket] += (long)Math.Round(x * 100.0);
            SumZ[bucket] += (long)Math.Round(z * 100.0);
        }

        public bool Matches(CityFingerprint other, int bucket)
        {
            if (Counts[bucket] != other.Counts[bucket])
            {
                return false;
            }

            double tolerance = FixedTolerance + TolerancePerItem * Counts[bucket];
            return Math.Abs((double)SumX[bucket] - other.SumX[bucket]) <= tolerance &&
                   Math.Abs((double)SumZ[bucket] - other.SumZ[bucket]) <= tolerance;
        }
    }

    /// <summary>
    ///     Decides from the host's fingerprints when this city has really drifted. Edits are always on their way
    ///     between the games, so each of the host's fingerprints is compared several times over a few seconds, and
    ///     a bucket counts only when it matched in none of those comparisons, several fingerprints in a row.
    /// </summary>
    public sealed class DriftTracker
    {
        /// <summary>Fingerprints in a row a bucket must differ from.</summary>
        public const int RoundsToConfirm = 3;

        // a few zoned buildings differing isn't worth reloading the city for
        private const int GrownAllowance = 5;
        private const int GrownAllowanceDivisor = 50;

        private readonly int[] _failedRounds = new int[CityFingerprint.Size];
        private readonly bool[] _matched = new bool[CityFingerprint.Size];
        private readonly int[] _countDifference = new int[CityFingerprint.Size];
        private CityFingerprint _host;

        /// <summary>Confirmed differences by <see cref="FingerprintKind" />.</summary>
        public int[] Drift { get; private set; } = new int[CityFingerprint.Kinds];

        /// <summary>
        ///     The buckets with confirmed differences, without a kind that is still within its allowance.
        /// </summary>
        public int[] DriftedBuckets()
        {
            var buckets = new List<int>();
            for (int i = 0; i < CityFingerprint.Size; i++)
            {
                if (_failedRounds[i] >= RoundsToConfirm && Drift[i / CityFingerprint.BucketsPerKind] > 0)
                {
                    buckets.Add(i);
                }
            }

            return buckets.ToArray();
        }

        /// <summary>Whether a fingerprint from the host is being compared.</summary>
        public bool Comparing => _host != null;

        public void Reset()
        {
            _host = null;
            Array.Clear(_failedRounds, 0, _failedRounds.Length);
            Drift = new int[CityFingerprint.Kinds];
        }

        public void Begin(CityFingerprint host)
        {
            _host = host;
            Array.Clear(_matched, 0, _matched.Length);
        }

        /// <summary>
        ///     Compares this city as it is now. True when everything has matched, so no more samples are needed.
        /// </summary>
        public bool Sample(CityFingerprint local)
        {
            bool all = true;
            for (int i = 0; i < CityFingerprint.Size; i++)
            {
                if (_matched[i])
                {
                    continue;
                }

                _matched[i] = _host.Matches(local, i);
                _countDifference[i] = local.Counts[i] - _host.Counts[i];
                all &= _matched[i];
            }

            return all;
        }

        /// <summary>
        ///     Ends the comparison with the current fingerprint and updates <see cref="Drift" />.
        /// </summary>
        public void End()
        {
            var drift = new int[CityFingerprint.Kinds];
            int grown = 0;
            for (int i = 0; i < CityFingerprint.Size; i++)
            {
                int kind = i / CityFingerprint.BucketsPerKind;
                if (kind == (int)FingerprintKind.GrownBuildings)
                {
                    grown += _host.Counts[i];
                }

                _failedRounds[i] = _matched[i] ? 0 : Math.Min(_failedRounds[i] + 1, RoundsToConfirm);
                if (_failedRounds[i] >= RoundsToConfirm)
                {
                    // equal counts but different positions: something moved
                    drift[kind] += Math.Max(1, Math.Abs(_countDifference[i]));
                }
            }

            if (drift[(int)FingerprintKind.GrownBuildings] <= Math.Max(GrownAllowance, grown / GrownAllowanceDivisor))
            {
                drift[(int)FingerprintKind.GrownBuildings] = 0;
            }

            Drift = drift;
            _host = null;
        }
    }
}
