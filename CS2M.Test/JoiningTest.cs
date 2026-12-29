using System.IO;
using CS2M.Networking;
using NUnit.Framework;

namespace CS2M.Test
{
    public class PlayerIdentityTest
    {
        private string _folder;
        private string _file;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _file = Path.Combine(_folder, "CS2M", "player.key");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }
        }

        [Test]
        public void TheKeyIsKept()
        {
            PlayerIdentity first = PlayerIdentity.LoadOrCreate(_file, out string problem);
            Assert.That(problem, Is.Null);
            Assert.That(PlayerIdentity.LoadOrCreate(_file, out _).PublicKey, Is.EqualTo(first.PublicKey));
        }

        [Test]
        public void ADamagedFileIsReplaced()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            foreach (string text in new[] { "", "not a key", "AAAA" })
            {
                File.WriteAllText(_file, text);
                PlayerIdentity made = PlayerIdentity.LoadOrCreate(_file, out string problem);
                Assert.That(problem, Is.Null);
                Assert.That(PlayerIdentity.LoadOrCreate(_file, out _).PublicKey, Is.EqualTo(made.PublicKey));
            }
        }

        [Test]
        public void WithoutAPlaceToKeepItThereIsStillAKey()
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, "CS2M"), "a file where the folder should be");
            Assert.That(PlayerIdentity.LoadOrCreate(_file, out string problem), Is.Not.Null);
            Assert.That(problem, Is.Not.Null);
        }

        [Test]
        public void OnlyItsOwnSignatureForThisConnectionCounts()
        {
            byte[] binding = new byte[32];
            byte[] other = new byte[32];
            other[0] = 1;
            PlayerIdentity ann = PlayerIdentity.Create();
            PlayerIdentity bob = PlayerIdentity.Create();
            string id = PlayerIdentity.Verify(ann.PublicKey, ann.Sign(binding), binding);
            Assert.That(id, Is.EqualTo(PlayerIdentity.IdOf(ann.PublicKey)).And.Match("^[0-9a-f]{32}$"));
            Assert.That(id, Is.Not.EqualTo(PlayerIdentity.IdOf(bob.PublicKey)));
            Assert.That(PlayerIdentity.Verify(ann.PublicKey, bob.Sign(binding), binding), Is.Null);
            Assert.That(PlayerIdentity.Verify(ann.PublicKey, ann.Sign(other), binding), Is.Null);
        }

        [Test]
        public void NonsenseIsRefused()
        {
            byte[] binding = new byte[32];
            byte[] key = PlayerIdentity.Create().PublicKey;
            Assert.That(PlayerIdentity.Verify(null, null, binding), Is.Null);
            Assert.That(PlayerIdentity.Verify(new byte[5], new byte[64], binding), Is.Null);
            Assert.That(PlayerIdentity.Verify(key, new byte[5], binding), Is.Null);
            Assert.That(PlayerIdentity.Verify(key, new byte[64], binding), Is.Null);
            Assert.That(PlayerIdentity.Verify(new byte[32], new byte[64], binding), Is.Null);
        }
    }

    public class JoinLimiterTest
    {
        private double _time;

        private JoinLimiter New() => new JoinLimiter(() => _time);

        [Test]
        public void AFewJoinsInARowThenOneAMinute()
        {
            JoinLimiter limiter = New();
            for (int i = 0; i < 4; i++)
            {
                Assert.That(limiter.TryJoin("ann", "1"), Is.True);
            }

            Assert.That(limiter.TryJoin("ann", "1"), Is.False);
            _time += 61;
            Assert.That(limiter.TryJoin("ann", "1"), Is.True);
            Assert.That(limiter.TryJoin("ann", "1"), Is.False);
        }

        [Test]
        public void NeitherANewAddressNorANewKeyGetsAroundIt()
        {
            JoinLimiter limiter = New();
            for (int i = 0; i < 4; i++)
            {
                limiter.TryJoin("ann", "address" + i);
            }

            Assert.That(limiter.TryJoin("ann", "another"), Is.False);
            for (int i = 0; i < 8; i++)
            {
                Assert.That(limiter.TryJoin("key" + i, "same"), Is.True);
            }

            Assert.That(limiter.TryJoin("another key", "same"), Is.False);
            Assert.That(limiter.TryJoin("bob", "elsewhere"), Is.True);
        }

        [Test]
        public void ALostConnectionCanBeRestored()
        {
            // The mod's own attempts, with a connection that drops again each time
            JoinLimiter limiter = New();
            Assert.That(limiter.TryJoin("ann", "1"), Is.True);
            foreach (double wait in new[] { 3, 5, 10 })
            {
                _time += wait;
                Assert.That(limiter.TryJoin("ann", "1"), Is.True);
            }
        }

        [Test]
        public void WhoWasTurnedAwayWaits()
        {
            JoinLimiter limiter = New();
            limiter.Refuse("ann", "1");
            Assert.That(limiter.WasRefused("ann", "2"), Is.True);
            Assert.That(limiter.WasRefused("new key", "1"), Is.True);
            Assert.That(limiter.WasRefused("bob", "2"), Is.False);
            _time += 121;
            Assert.That(limiter.WasRefused("ann", "1"), Is.False);
        }

        [Test]
        public void ManyPlayersDontPileUpOrFreeTheOneWhoIsLimited()
        {
            JoinLimiter limiter = New();
            for (int i = 0; i < 10000; i++)
            {
                _time += 0.001;
                limiter.TryJoin("p" + i, "a" + i);
            }

            limiter.Refuse("ann", "1");
            Assert.That(limiter.WasRefused("ann", "1"), Is.True);
        }
    }

    public class BanListTest
    {
        [Test]
        public void ABanCoversThePlayerAndTheAddress()
        {
            var bans = new BanList();
            bans.Add("ann", "10.0.0.1");
            bans.Add("ann", "10.0.0.1");
            Assert.That(bans.Count, Is.EqualTo(1));
            Assert.That(bans.HasPlayer("ann") && bans.HasAddress("10.0.0.1"), Is.True);
            Assert.That(bans.HasPlayer("bob") || bans.HasAddress("10.0.0.2"), Is.False);
            Assert.That(bans.HasPlayer("") || bans.HasPlayer(null) || bans.HasAddress(""), Is.False);
        }

        [Test]
        public void BansFromOlderVersionsStillCount()
        {
            var bans = new BanList();
            bans.Load("10.0.0.1;fe80::1");
            Assert.That(bans.HasAddress("10.0.0.1") && bans.HasAddress("fe80::1"), Is.True);
            bans.Add("ann", "10.0.0.2");
            var again = new BanList();
            again.Load(bans.Save());
            Assert.That(again.Count, Is.EqualTo(3));
            Assert.That(again.HasPlayer("ann") && again.HasAddress("10.0.0.2") && again.HasAddress("fe80::1"), Is.True);
            Assert.That(again.Save(), Is.EqualTo("10.0.0.1;fe80::1;ann,10.0.0.2"));
        }

        [Test]
        public void ClearLiftsAll()
        {
            var bans = new BanList();
            bans.Load(null);
            bans.Load("");
            Assert.That(bans.Count, Is.Zero);
            bans.Load("10.0.0.1");
            bans.Clear();
            Assert.That(bans.Count, Is.Zero);
            Assert.That(bans.Save(), Is.Empty);
        }
    }
}
