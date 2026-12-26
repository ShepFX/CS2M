using CS2M.Util;
using NUnit.Framework;

namespace CS2M.Test
{
    public class CompatRulesTest
    {
        [TestCase("1.6.2f1 (768.21d1) [6300.27778]", "1.6.2f1 (768.21d1) [6300.27778]", true)]
        [TestCase("1.6.2f1 (768.21d1) [6300.27778]", "1.6.2f1 (771.4) [6301.112]", true)]
        // Game Pass and Steam builds of the same release
        [TestCase("1.7.0f1 (1443.a691) [6383.22092]", "1.7.0f1 (1452.d68f) [6384.36357]", true)]
        [TestCase("1.7.0f1 (1443.a691) [6383.22092]", "1.6.4f1 (1443.a691) [6383.22092]", false)]
        [TestCase("1.6.2f1 (768.21d1) [6300.27778]", "1.6.2f1", true)]
        [TestCase("1.5.7f1 (1.1) [1.1]", "1.5.8f1 (1.1) [1.1]", false)]
        [TestCase("1.6.2f1 (1.1) [1.1]", "1.6.2f2 (1.1) [1.1]", false)]
        [TestCase("1.6.2f1", "1.6.2f10", false)]
        [TestCase("", "", false)]
        [TestCase(null, null, false)]
        [TestCase("1.6.2f1", null, false)]
        public void SameRelease(string a, string b, bool same)
        {
            Assert.That(CompatRules.SameRelease(a, b), Is.EqualTo(same));
            Assert.That(CompatRules.SameRelease(b, a), Is.EqualTo(same));
        }

        [Test]
        public void SameDlcs()
        {
            Assert.That(CompatRules.SameDlcs(new[] { 1, 2 }, new[] { 2, 1 }), Is.True);
            Assert.That(CompatRules.SameDlcs(new[] { 1, 2, 2 }, new[] { 1, 2 }), Is.True);
            Assert.That(CompatRules.SameDlcs(new[] { 1, 1 }, new[] { 1, 2 }), Is.False);
            Assert.That(CompatRules.SameDlcs(new[] { 1 }, new[] { 1, 2 }), Is.False);
            Assert.That(CompatRules.SameDlcs(new int[0], null), Is.True);
        }

        [TestCase("JadeRoadRadio", true)]
        [TestCase("DeluxeRelaxRadio", true)]
        [TestCase("Cold Wave Channel", true)]
        [TestCase("CornerStreetBeats", true)]
        [TestCase("Synth & Steel Radio", true)]
        [TestCase("BridgesAndPorts", false)]
        [TestCase("SanFranciscoSet", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsMusicPack(string name, bool music)
        {
            Assert.That(CompatRules.IsMusicPack(name), Is.EqualTo(music));
        }
    }
}
