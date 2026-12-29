using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CS2M.Util
{
    /// <summary>
    ///     What host and joiner may differ in when their games come from different stores (Steam, Microsoft
    ///     Store / Game Pass) or platforms. Plain data only, no game types, so it can be tested without the game.
    /// </summary>
    public static class CompatRules
    {
        // Music packs whose internal name may not end in "Radio" (letters and digits only, lower case)
        private static readonly string[] MusicPacks =
            { "softrock", "coldwave", "cloudlounge", "synthsteel", "synthandsteel", "smoothvibes", "cornerstreetbeats" };

        /// <summary>
        ///     The release part of a game version: "1.6.2f1 (768.21d1) [6300.27778]" -> "1.6.2f1".
        ///     The rest identifies the build, which stores may each have their own of.
        /// </summary>
        public static string Release(string gameVersion)
        {
            string text = (gameVersion ?? "").Trim();
            int end = text.IndexOf(' ');
            return end < 0 ? text : text.Substring(0, end);
        }

        /// <summary>
        ///     Whether two game versions are the same release, whichever build of it.
        ///     Hotfixes have their own release number, so they still count as different.
        /// </summary>
        public static bool SameRelease(string a, string b)
        {
            string release = Release(a);
            return release.Length > 0 && string.Equals(release, Release(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        ///     The DLCs in <paramref name="have" /> that <paramref name="other" /> lacks. A joiner may have extra
        ///     DLCs, but none of the host's may be missing.
        /// </summary>
        public static HashSet<int> ExtraDlcs(IEnumerable<int> have, IEnumerable<int> other)
        {
            var extra = new HashSet<int>(have ?? Enumerable.Empty<int>());
            extra.ExceptWith(other ?? Enumerable.Empty<int>());
            return extra;
        }

        /// <summary>
        ///     Whether a mod is CS2M itself: its Paradox Mods page, or one of its own assemblies. Its version is
        ///     compared on its own, so it is never listed as a mod the other side needs, however it was installed.
        /// </summary>
        public static bool IsCs2m(string platformId, string assemblyName)
        {
            return platformId == "164823" || assemblyName == "CS2M" || assemblyName == "CS2M.API" ||
                   assemblyName == "CS2M.BaseGame";
        }

        /// <summary>
        ///     Whether a DLC only adds a radio station: only its owner hears it, so players may differ on it.
        /// </summary>
        public static bool IsMusicPack(string internalName)
        {
            var name = new StringBuilder();
            foreach (char c in internalName ?? "")
            {
                if (char.IsLetterOrDigit(c))
                {
                    name.Append(char.ToLowerInvariant(c));
                }
            }

            string plain = name.ToString();
            return plain.EndsWith("radio", StringComparison.Ordinal) ||
                   MusicPacks.Any(pack => plain.StartsWith(pack, StringComparison.Ordinal));
        }
    }
}
