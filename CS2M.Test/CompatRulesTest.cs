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
        public void ExtraDlcs()
        {
            Assert.That(CompatRules.ExtraDlcs(new[] { 1, 2 }, new[] { 2, 1, 1 }), Is.Empty);
            Assert.That(CompatRules.ExtraDlcs(new[] { 1, 2, 2 }, new[] { 1 }), Is.EquivalentTo(new[] { 2 }));
            Assert.That(CompatRules.ExtraDlcs(new[] { 1 }, new[] { 1, 2 }), Is.Empty);
            Assert.That(CompatRules.ExtraDlcs(new[] { 3 }, null), Is.EquivalentTo(new[] { 3 }));
            Assert.That(CompatRules.ExtraDlcs(null, new[] { 3 }), Is.Empty);
        }

        [TestCase("164823", null, true)]
        [TestCase("164823", "CS2M", true)]
        // A copy in the local Mods folder has no page
        [TestCase(null, "CS2M", true)]
        [TestCase("", "CS2M.API", true)]
        [TestCase(null, "CS2M.BaseGame", true)]
        [TestCase("75426", "I18NEverywhere", false)]
        [TestCase(null, "CS2MTools", false)]
        [TestCase("", "", false)]
        [TestCase(null, null, false)]
        public void IsCs2m(string platformId, string assembly, bool own)
        {
            Assert.That(CompatRules.IsCs2m(platformId, assembly), Is.EqualTo(own));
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
