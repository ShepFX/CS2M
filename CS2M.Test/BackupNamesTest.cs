using System;
using System.Collections.Generic;
using System.Linq;
using CS2M.Util;
using NUnit.Framework;

namespace CS2M.Test
{
    public class BackupNamesTest
    {
        private static readonly DateTime Start = new DateTime(2026, 1, 31, 18, 5, 9);

        // One backup an hour, each written ten seconds after its name was made
        private static List<KeyValuePair<string, DateTime>> Backups(string city, int count)
        {
            return Enumerable.Range(0, count).Select(i => new KeyValuePair<string, DateTime>(
                BackupNames.Create(city, Start.AddHours(i)), Start.AddHours(i).AddSeconds(10))).ToList();
        }

        [Test]
        public void NamesAreSafeFileNames()
        {
            Assert.That(BackupNames.Create("Pagedale", Start), Is.EqualTo("Pagedale - CS2M backup 2026-01-31 18-05-09"));
            Assert.That(BackupNames.Create(" A/B: \"C\"? ", Start), Is.EqualTo("A_B_ _C__ - CS2M backup 2026-01-31 18-05-09"));
            Assert.That(BackupNames.Create(null, Start), Does.StartWith("City - "));
            Assert.That(BackupNames.Create("  ", Start), Does.StartWith("City - "));
            Assert.That(BackupNames.Create(new string('x', 500), Start).Length, Is.LessThan(110));
        }

        [Test]
        public void KeepsTheNewestBackups()
        {
            List<KeyValuePair<string, DateTime>> saves = Backups("Pagedale", BackupNames.KeepPerCity + 2);
            Assert.That(BackupNames.Outdated("Pagedale", Enumerable.Reverse(saves)), Is.EqualTo(new[] { saves[0].Key, saves[1].Key }));
            Assert.That(BackupNames.Outdated("Pagedale", saves.Skip(2)), Is.Empty);
        }

        [Test]
        public void LeavesOtherSavesAlone()
        {
            List<KeyValuePair<string, DateTime>> saves = Backups("Pagedale", BackupNames.KeepPerCity);
            saves.AddRange(Backups("Pagedale 2", BackupNames.KeepPerCity));
            saves.Add(new KeyValuePair<string, DateTime>("Pagedale", Start.AddYears(-1)));
            saves.Add(new KeyValuePair<string, DateTime>("Pagedale - CS2M backup of mine", Start.AddYears(-1)));
            saves.Add(new KeyValuePair<string, DateTime>(null, Start));
            Assert.That(BackupNames.Outdated("Pagedale", saves), Is.Empty);
        }

        [Test]
        public void KeepsABackupThePlayerSavedOver()
        {
            List<KeyValuePair<string, DateTime>> saves = Backups("Pagedale", BackupNames.KeepPerCity + 2);
            saves[0] = new KeyValuePair<string, DateTime>(saves[0].Key, Start.AddHours(1));
            Assert.That(BackupNames.Outdated("Pagedale", saves), Is.EqualTo(new[] { saves[1].Key }));
        }
    }
}
