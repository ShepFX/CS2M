using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace CS2M.Networking
{
    /// <summary>
    ///     Host: how often the same player may join. Every join costs the host a save of the whole city, so someone who
    ///     keeps leaving and coming back could keep the host's game frozen. Counted per install and per address, as a
    ///     player can throw away the one or change the other. Main thread only.
    /// </summary>
    public class JoinLimiter
    {
        // Enough for a bad connection that needs a few attempts
        private const double PlayerJoins = 4;
        private const double PlayerSecondsPerJoin = 60;

        // Several players can share an address
        private const double AddressJoins = 8;
        private const double AddressSecondsPerJoin = 30;

        // Somebody the host just turned away can't ask again right after
        private const double RefusedSeconds = 2 * 60;

        private const int MaxEntries = 2048;

        private class Entry
        {
            public double Left;
            public double At;
            public double RefusedUntil = double.NegativeInfinity;
        }

        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        private readonly Func<double> _now;

        public JoinLimiter(Func<double> now = null)
        {
            if (now == null)
            {
                Stopwatch clock = Stopwatch.StartNew();
                now = () => clock.Elapsed.TotalSeconds;
            }

            _now = now;
        }

        /// <summary>
        ///     Whether the host turned this player, or someone at their address, away just now.
        /// </summary>
        public bool WasRefused(string player, string address) =>
            _now() < Find("p:" + player, PlayerJoins).RefusedUntil || _now() < Find("a:" + address, AddressJoins).RefusedUntil;

        public void Refuse(string player, string address)
        {
            Find("p:" + player, PlayerJoins).RefusedUntil = _now() + RefusedSeconds;
            Find("a:" + address, AddressJoins).RefusedUntil = _now() + RefusedSeconds;
        }

        /// <summary>
        ///     Counts a join. False when there were too many lately; that one doesn't count.
        /// </summary>
        public bool TryJoin(string player, string address)
        {
            Entry byPlayer = Refill(Find("p:" + player, PlayerJoins), PlayerJoins, PlayerSecondsPerJoin);
            Entry byAddress = Refill(Find("a:" + address, AddressJoins), AddressJoins, AddressSecondsPerJoin);
            if (byPlayer.Left < 1 || byAddress.Left < 1)
            {
                return false;
            }

            byPlayer.Left--;
            byAddress.Left--;
            return true;
        }

        private Entry Refill(Entry entry, double most, double secondsPerJoin)
        {
            double now = _now();
            entry.Left = Math.Min(most, entry.Left + (now - entry.At) / secondsPerJoin);
            entry.At = now;
            return entry;
        }

        private Entry Find(string key, double joins)
        {
            if (!_entries.TryGetValue(key, out Entry entry))
            {
                if (_entries.Count >= MaxEntries)
                {
                    foreach (string old in _entries.OrderBy(pair => pair.Value.At).Take(MaxEntries / 4)
                                 .Select(pair => pair.Key).ToList())
                    {
                        _entries.Remove(old);
                    }
                }

                entry = new Entry { Left = joins, At = _now() };
                _entries[key] = entry;
            }

            return entry;
        }
    }
}
