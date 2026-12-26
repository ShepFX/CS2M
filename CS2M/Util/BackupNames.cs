using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CS2M.Util
{
    /// <summary>
    ///     Names of the backup saves made when hosting starts, "City - CS2M backup 2026-01-31 18-05-09", and which
    ///     of them may be deleted.
    /// </summary>
    public static class BackupNames
    {
        /// <summary>
        ///     Backups kept per city; older ones are deleted.
        /// </summary>
        public const int KeepPerCity = 5;

        private const string Infix = " - CS2M backup ";
        private const string TimeFormat = "yyyy-MM-dd HH-mm-ss";
        private const string UnnamedCity = "City";
        private const int MaxCityLength = 60;
        private const string NotInFileNames = "<>:\"/\\|?*";

        // How long after the time in its name a backup's file may have been written
        private static readonly TimeSpan MaxSaveTime = TimeSpan.FromMinutes(5);

        public static string Create(string cityName, DateTime now)
        {
            return CityPart(cityName) + Infix + now.ToString(TimeFormat, CultureInfo.InvariantCulture);
        }

        /// <summary>
        ///     The backups of a city that are too many, oldest first. Leaves out saves with a backup's name that
        ///     were written later than the name says: the player loaded that backup, played on and saved over it, so
        ///     it's their own save now.
        /// </summary>
        /// <param name="cityName">The city's name.</param>
        /// <param name="saves">All saves: their name and the local time they were written.</param>
        public static List<string> Outdated(string cityName, IEnumerable<KeyValuePair<string, DateTime>> saves)
        {
            string prefix = CityPart(cityName) + Infix;
            var backups = new List<KeyValuePair<string, DateTime>>();
            foreach (KeyValuePair<string, DateTime> save in saves)
            {
                if (save.Key != null && save.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                    DateTime.TryParseExact(save.Key.Substring(prefix.Length), TimeFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out DateTime made) &&
                    save.Value >= made.AddSeconds(-2) && save.Value <= made + MaxSaveTime)
                {
                    backups.Add(new KeyValuePair<string, DateTime>(save.Key, made));
                }
            }

            return backups.OrderByDescending(b => b.Value).Skip(KeepPerCity).Select(b => b.Key).Reverse().ToList();
        }

        private static string CityPart(string cityName)
        {
            var name = new StringBuilder();
            foreach (char c in (cityName ?? "").Trim())
            {
                name.Append(char.IsControl(c) || NotInFileNames.IndexOf(c) >= 0 ? '_' : c);
            }

            if (name.Length > MaxCityLength)
            {
                // Not through the middle of a surrogate pair
                name.Length = char.IsHighSurrogate(name[MaxCityLength - 1]) ? MaxCityLength - 1 : MaxCityLength;
            }

            string city = name.ToString().Trim();
            return city.Length == 0 ? UnnamedCity : city;
        }
    }
}
