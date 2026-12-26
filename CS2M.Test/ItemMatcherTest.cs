using System.Collections.Generic;
using CS2M.BaseGame;
using NUnit.Framework;

namespace CS2M.Test
{
    public class ItemMatcherTest
    {
        private static CityItem Item(string name, float x, float z = 0f, float size = 0f, float height = 0f) =>
            new CityItem { Name = name, X = x, Z = z, Size = size, Height = height };

        private static void Compare(CityItem[] host, CityItem[] here, int[] missing, int[] extra)
        {
            ItemMatcher.Compare(host, here, out List<int> onlyHost, out List<int> onlyHere);
            Assert.That(onlyHost, Is.EqualTo(missing));
            Assert.That(onlyHere, Is.EqualTo(extra));
        }

        [Test]
        public void SmallDifferencesMatchInAnyOrder()
        {
            Compare(new[] { Item("a", 10f), Item("a", 20f) }, new[] { Item("a", 20.3f), Item("a", 9.8f) }, new int[0], new int[0]);
        }

        [Test]
        public void ItemsOnBothSidesOfACellBorderMatch()
        {
            Compare(new[] { Item("a", -0.1f, 5.01f) }, new[] { Item("a", 0.1f, 4.99f) }, new int[0], new int[0]);
        }

        [Test]
        public void MissingAndExtraItemsAreFound()
        {
            Compare(new[] { Item("a", 1f), Item("a", 50f) }, new[] { Item("a", 1f), Item("a", 90f) }, new[] { 1 }, new[] { 1 });
        }

        [Test]
        public void AnotherNameOrLengthIsAnotherItem()
        {
            Compare(new[] { Item("a", 1f) }, new[] { Item("b", 1f) }, new[] { 0 }, new[] { 0 });
            Compare(new[] { Item("a", 1f, size: 8f) }, new[] { Item("a", 1f, size: 80f) }, new[] { 0 }, new[] { 0 });
        }

        [Test]
        public void TwoAtOneSpotNeedTwo()
        {
            Compare(new[] { Item("a", 1f), Item("a", 1f) }, new[] { Item("a", 1f) }, new[] { 1 }, new int[0]);
        }

        [Test]
        public void RoadsAboveEachOtherAreDifferent()
        {
            Compare(new[] { Item("a", 1f, height: 10f) }, new[] { Item("a", 1f, height: 18f), Item("a", 1f, height: 11f) },
                new int[0], new[] { 0 });
        }

        [Test]
        public void OnlyConfirmedBucketsAreRepaired()
        {
            int road = CityFingerprint.Bucket(FingerprintKind.Networks, "Road");
            var host = new CityFingerprint();
            host.Add(road, 1f, 1f);
            var tracker = new DriftTracker();
            for (int i = 0; i < DriftTracker.RoundsToConfirm; i++)
            {
                Assert.That(tracker.DriftedBuckets(), Is.Empty);
                tracker.Begin(host);
                tracker.Sample(new CityFingerprint());
                tracker.End();
            }

            Assert.That(tracker.DriftedBuckets(), Is.EqualTo(new[] { road }));
            Assert.That(CityFingerprint.KindOf(road), Is.EqualTo(FingerprintKind.Networks));
        }
    }
}
