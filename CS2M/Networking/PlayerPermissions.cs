using System;
using System.Collections.Generic;
using System.Diagnostics;
using CS2M.BaseGame;

namespace CS2M.Networking
{
    /// <summary>
    ///     Host: what each player may do. Kept by install (<see cref="PlayerIdentity" />) until the game closes, so
    ///     leaving and joining again, under another name too, doesn't lift anything. Main thread only.
    /// </summary>
    public class PlayerPermissions
    {
        // Right after something is turned off, what the player did before their game heard of it still arrives.
        // Refusing that would leave it only on their side.
        private const double GraceSeconds = 3;

        private class Entry
        {
            public Permission Allowed;
            public Permission Before;
            public double ChangedAt;
        }

        private readonly Dictionary<string, Entry> _players =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        private readonly Func<double> _now;

        public PlayerPermissions(Func<double> now = null)
        {
            if (now == null)
            {
                Stopwatch clock = Stopwatch.StartNew();
                now = () => clock.Elapsed.TotalSeconds;
            }

            _now = now;
        }

        /// <summary>
        ///     What players get who join for the first time.
        /// </summary>
        public Permission Default { get; set; } = Permission.All;

        /// <summary>
        ///     What a player may do. The first call for a player (when they join) gives them the default.
        /// </summary>
        public Permission Get(string player) => Find(player).Allowed;

        public void Set(string player, Permission allowed)
        {
            Entry entry = Find(player);
            entry.Before = Effective(entry);
            entry.Allowed = allowed & Permission.All;
            entry.ChangedAt = _now();
        }

        /// <summary>
        ///     Whether the host accepts something that needs any one of these permissions.
        /// </summary>
        public bool Accepts(string player, Permission needed) => Permissions.Allows(Effective(Find(player)), needed);

        private Permission Effective(Entry entry) =>
            _now() - entry.ChangedAt < GraceSeconds ? entry.Allowed | entry.Before : entry.Allowed;

        private Entry Find(string player)
        {
            player = player ?? "";
            if (!_players.TryGetValue(player, out Entry entry))
            {
                entry = new Entry { Allowed = Default, Before = Default, ChangedAt = double.NegativeInfinity };
                _players[player] = entry;
            }

            return entry;
        }
    }
}
