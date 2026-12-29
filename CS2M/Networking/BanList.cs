using System;
using System.Collections.Generic;
using System.Linq;

namespace CS2M.Networking
{
    /// <summary>
    ///     Host: who may not join. A ban covers the player's install (<see cref="PlayerIdentity" />) and the address they
    ///     had, so neither a new address nor a reinstalled mod gets around it by itself. Stays on the host's PC and is
    ///     never logged or sent anywhere.
    /// </summary>
    public class BanList
    {
        // The player is empty for bans from before players had an id
        private readonly List<(string Player, string Address)> _bans = new List<(string, string)>();

        public int Count => _bans.Count;

        public bool HasAddress(string address) =>
            !string.IsNullOrEmpty(address) && _bans.Any(ban => ban.Address == address);

        public bool HasPlayer(string player) =>
            !string.IsNullOrEmpty(player) && _bans.Any(ban => ban.Player == player);

        public void Add(string player, string address)
        {
            (string, string) ban = (player ?? "", address ?? "");
            if (ban != ("", "") && !_bans.Contains(ban))
            {
                _bans.Add(ban);
            }
        }

        public void Clear() => _bans.Clear();

        /// <summary>
        ///     Reads the saved form: "player,address" or, from older versions, only "address", separated by ';'.
        /// </summary>
        public void Load(string text)
        {
            foreach (string item in (text ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int comma = item.IndexOf(',');
                Add(comma < 0 ? "" : item.Substring(0, comma).Trim(), item.Substring(comma + 1).Trim());
            }
        }

        public string Save() =>
            string.Join(";", _bans.Select(ban => ban.Player.Length == 0 ? ban.Address : ban.Player + "," + ban.Address));
    }
}
