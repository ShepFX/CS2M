using System.Threading;
using CS2M.BaseGame;
using NUnit.Framework;

namespace CS2M.Test
{
    public class FrameBudgetTest
    {
        [Test]
        public void LastsAsLongAsAsked()
        {
            Assert.That(FrameBudget.Start(60000).Spent, Is.False);
            FrameBudget budget = FrameBudget.Start(5);
            Thread.Sleep(30);
            Assert.That(budget.Spent, Is.True);
        }

        [Test]
        public void StartsAgainEveryFrame()
        {
            FrameBudget budget = FrameBudget.Start(0);
            Assert.That(budget.Spent, Is.True);
            budget = FrameBudget.Start(60000);
            Assert.That(budget.Spent, Is.False);
        }
    }
}
