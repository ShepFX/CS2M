using System.Collections.Generic;
using System.Linq;
using CS2M.BaseGame;
using NUnit.Framework;

namespace CS2M.Test
{
    public class HazardPlanTest
    {
        private static HazardState Fire(float strength = 10f) => new HazardState { Burning = true, Fire = strength };

        private static Dictionary<int, HazardState> Forest(int trees, float strength = 10f) =>
            Enumerable.Range(0, trees).ToDictionary(i => i, i => Fire(strength));

        [Test]
        public void NewFireIsSentAtOnce()
        {
            var plan = new HazardPlan<int>();
            plan.Step(new Dictionary<int, HazardState>(), 0f);
            plan.Step(new Dictionary<int, HazardState> { [1] = Fire() }, 1f);
            Assert.That(plan.Send, Is.EqualTo(new[] { 1 }));
            plan.Step(new Dictionary<int, HazardState> { [1] = Fire(11f) }, 2f);
            Assert.That(plan.Send, Is.Empty);
        }

        [Test]
        public void CollapseClearingAndEndAreSentAtOnce()
        {
            var plan = new HazardPlan<int>();
            plan.Step(new Dictionary<int, HazardState> { [1] = Fire() }, 0f);
            plan.Step(new Dictionary<int, HazardState> { [1] = new HazardState { Destroyed = true, Cleared = -1f } }, 1f);
            Assert.That(plan.Send, Is.EqualTo(new[] { 1 }));
            plan.Step(new Dictionary<int, HazardState> { [1] = new HazardState { Destroyed = true, Cleared = 0.99f } }, 2f);
            plan.Step(new Dictionary<int, HazardState> { [1] = new HazardState { Destroyed = true, Cleared = 1f } }, 3f);
            Assert.That(plan.Send, Is.EqualTo(new[] { 1 }));
            plan.Step(new Dictionary<int, HazardState>(), 4f);
            Assert.That(plan.Gone, Is.EqualTo(new[] { 1 }));
            plan.Step(new Dictionary<int, HazardState>(), 5f);
            Assert.That(plan.Gone, Is.Empty);
        }

        [Test]
        public void DamageFromBeforeHostingIsNotSent()
        {
            var damaged = new Dictionary<int, HazardState> { [1] = new HazardState { FireDamage = 0.5f } };
            var plan = new HazardPlan<int>();
            for (int i = 0; i < 30; i++)
            {
                plan.Step(damaged, i);
                Assert.That(plan.Send, Is.Empty);
            }
        }

        [Test]
        public void ForestFireIsLimitedAndEveryTreeGetsItsTurn()
        {
            var plan = new HazardPlan<int>();
            plan.Step(new Dictionary<int, HazardState>(), 0f);
            plan.Step(Forest(1000), 1f);
            Assert.That(plan.Send, Has.Count.EqualTo(1000));
            var seen = new HashSet<int>();
            for (int i = 0; i < 14; i++)
            {
                plan.Step(Forest(1000, 50f), 2f + i);
                Assert.That(plan.Send, Has.Count.LessThanOrEqualTo(HazardPlan<int>.PerStep));
                seen.UnionWith(plan.Send);
            }

            Assert.That(seen, Has.Count.EqualTo(1000));
        }

        [Test]
        public void RoundRepeatsEverythingBurning()
        {
            var plan = new HazardPlan<int>();
            var round = new HashSet<int>();
            int first = 0, last = 0;
            for (int i = 0; i < 5; i++)
            {
                plan.Step(Forest(450), i);
                first += plan.First ? 1 : 0;
                round.UnionWith(plan.Send);
                last += plan.Last ? 1 : 0;
                Assert.That(plan.Last, Is.EqualTo(i == 4));
            }

            Assert.That((first, last, round.Count), Is.EqualTo((1, 1, 450)));
            plan.Step(Forest(450), 5f);
            Assert.That(plan.First, Is.False);
            plan.Step(Forest(450), 14f);
            Assert.That(plan.First, Is.True);
        }

        [Test]
        public void RoundWithoutFiresEndsAtOnce()
        {
            var plan = new HazardPlan<int>();
            plan.Step(new Dictionary<int, HazardState>(), 0f);
            Assert.That(plan.First && plan.Last, Is.True);
        }
    }
}
