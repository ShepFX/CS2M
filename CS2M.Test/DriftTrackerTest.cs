using CS2M.BaseGame;
using NUnit.Framework;

namespace CS2M.Test
{
    public class DriftTrackerTest
    {
        private static readonly int Road = CityFingerprint.Bucket(FingerprintKind.Networks, "RoadPrefab/Small Road");
        private static readonly int School = CityFingerprint.Bucket(FingerprintKind.PlacedBuildings, "BuildingPrefab/School");
        private static readonly int House = CityFingerprint.Bucket(FingerprintKind.GrownBuildings, "ZonePrefab/Low Residential");

        private static CityFingerprint City(int roads, int houses = 0, float schoolX = 100f, float offset = 0f)
        {
            var city = new CityFingerprint();
            for (int i = 0; i < roads; i++)
            {
                city.Add(Road, i * 8f + offset, -i * 3f + offset);
            }

            for (int i = 0; i < houses; i++)
            {
                city.Add(House, i, i);
            }

            city.Add(School, schoolX, 50f);
            return city;
        }

        private static int[] Compare(DriftTracker tracker, CityFingerprint host, params CityFingerprint[] samples)
        {
            tracker.Begin(host);
            foreach (CityFingerprint sample in samples)
            {
                if (tracker.Sample(sample))
                {
                    break;
                }
            }

            tracker.End();
            return tracker.Drift;
        }

        private static int[] CompareRounds(CityFingerprint host, CityFingerprint local, int rounds)
        {
            var tracker = new DriftTracker();
            for (int i = 0; i < rounds; i++)
            {
                Compare(tracker, host, local);
            }

            return tracker.Drift;
        }

        [Test]
        public void SameCityMatches()
        {
            Assert.That(CompareRounds(City(1000), City(1000), 5), Is.All.Zero);
        }

        [Test]
        public void SmallPositionDifferencesMatch()
        {
            Assert.That(CompareRounds(City(1000), City(1000, offset: 0.002f), 5), Is.All.Zero);
        }

        [Test]
        public void MissingRoadsAreConfirmedAfterThreeRounds()
        {
            Assert.That(CompareRounds(City(1000), City(998), 2), Is.All.Zero);
            Assert.That(CompareRounds(City(1000), City(998), 3), Is.EqualTo(new[] { 2, 0, 0, 0, 0 }));
        }

        [Test]
        public void MovedBuildingIsFound()
        {
            Assert.That(CompareRounds(City(10), City(10, schoolX: 108f), 3), Is.EqualTo(new[] { 0, 1, 0, 0, 0 }));
        }

        [Test]
        public void EditsStillArrivingAreNotDrift()
        {
            var tracker = new DriftTracker();
            for (int i = 0; i < 10; i++)
            {
                // the newest road is only applied here before the second sample
                Compare(tracker, City(100 + i), City(99 + i), City(100 + i));
                Assert.That(tracker.Drift, Is.All.Zero);
            }
        }

        [Test]
        public void OneMatchStartsTheCountAgain()
        {
            var tracker = new DriftTracker();
            Compare(tracker, City(10), City(9));
            Compare(tracker, City(10), City(9));
            Compare(tracker, City(10), City(10));
            Compare(tracker, City(10), City(9));
            Assert.That(Compare(tracker, City(10), City(9)), Is.All.Zero);
            Assert.That(Compare(tracker, City(10), City(9))[0], Is.EqualTo(1));
            Assert.That(Compare(tracker, City(10), City(10)), Is.All.Zero);
        }

        [Test]
        public void AFewZonedBuildingsAreAllowed()
        {
            Assert.That(CompareRounds(City(1, 100), City(1, 95), 3), Is.All.Zero);
            Assert.That(CompareRounds(City(1, 100), City(1, 94), 3)[2], Is.EqualTo(6));
            Assert.That(CompareRounds(City(1, 1000), City(1, 980), 3), Is.All.Zero);
            Assert.That(CompareRounds(City(1, 1000), City(1, 979), 3)[2], Is.EqualTo(21));
        }

        [Test]
        public void WrongSizesAreInvalid()
        {
            int size = CityFingerprint.Size;
            Assert.That(CityFingerprint.IsValid(new int[size], new long[size], new long[size]), Is.True);
            Assert.That(CityFingerprint.IsValid(new int[size - 1], new long[size], new long[size]), Is.False);
            Assert.That(CityFingerprint.IsValid(new int[size], null, new long[size]), Is.False);
        }
    }
}
