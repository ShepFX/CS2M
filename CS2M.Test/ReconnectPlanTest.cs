using System.Collections.Generic;
using CS2M.Networking;
using NUnit.Framework;

namespace CS2M.Test
{
    public class ReconnectPlanTest
    {
        private static ReconnectPlan Joined()
        {
            var plan = new ReconnectPlan();
            plan.Joined(new ConnectionConfig());
            return plan;
        }

        [Test]
        public void NothingToGoBackToBeforeJoining()
        {
            Assert.That(new ReconnectPlan().PlanNext(0), Is.False);
        }

        [Test]
        public void WaitsLongerEachTimeThenGivesUp()
        {
            ReconnectPlan plan = Joined();
            var waits = new List<double>();
            double now = 0;
            while (plan.PlanNext(now))
            {
                double planned = now;
                while (!plan.TakeDue(now))
                {
                    now++;
                }

                waits.Add(now - planned);
                Assert.That(plan.TakeDue(now + 1000), Is.False, "due only once");
            }

            Assert.That(waits, Is.EqualTo(new[] { 3.0, 5, 10, 20, 30 }));
            Assert.That(plan.Attempt, Is.EqualTo(ReconnectPlan.MaxAttempts));
        }

        [TestCase(59, 2)]
        [TestCase(60, 1)]
        public void StartsOverOnlyAfterAStableMinute(double played, int expectedAttempt)
        {
            ReconnectPlan plan = Joined();
            plan.PlanNext(0);
            plan.TakeDue(3);
            plan.Playing(10);
            plan.Playing(40); // a resync doesn't restart the minute
            plan.PlanNext(10 + played);
            Assert.That(plan.Attempt, Is.EqualTo(expectedAttempt));
        }

        [Test]
        public void ForgetStopsAPlannedAttempt()
        {
            ReconnectPlan plan = Joined();
            plan.PlanNext(0);
            plan.Forget();
            Assert.That(plan.TakeDue(1000), Is.False);
            Assert.That(plan.PlanNext(1000), Is.False);
        }
    }
}
