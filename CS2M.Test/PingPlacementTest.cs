using CS2M.BaseGame;
using NUnit.Framework;

namespace CS2M.Test
{
    public class PingPlacementTest
    {
        private const float Wide = 16f / 9f;

        [Test]
        public void ShowsAtItsSpotWhenInView()
        {
            PingPlacement place = PingPlacement.Of(0.3f, 0.8f, 500f, Wide);
            Assert.That(place.AtEdge, Is.False);
            Assert.That(place.X, Is.EqualTo(0.3f));
            Assert.That(place.Y, Is.EqualTo(0.2f).Within(0.0001f));
        }

        [TestCase(3f, 0.53f, 0.93f, 0.47f, 0f)]
        [TestCase(-3f, 0.53f, 0.07f, 0.47f, 180f)]
        [TestCase(0.5f, 4f, 0.5f, 0.14f, -90f)]
        [TestCase(0.5f, -4f, 0.5f, 0.8f, 90f)]
        public void PointsToTheSideItIsOn(float x, float y, float hintX, float hintY, float angle)
        {
            PingPlacement place = PingPlacement.Of(x, y, 500f, Wide);
            Assert.That(place.AtEdge, Is.True);
            Assert.That(place.X, Is.EqualTo(hintX).Within(0.001f));
            Assert.That(place.Y, Is.EqualTo(hintY).Within(0.001f));
            Assert.That(System.Math.Abs(place.Angle), Is.EqualTo(System.Math.Abs(angle)).Within(0.1f));
            Assert.That(System.Math.Sin(place.Angle * System.Math.PI / 180), Is.EqualTo(System.Math.Sin(angle * System.Math.PI / 180)).Within(0.01f));
        }

        [Test]
        public void TurnsRoundWhatIsBehindTheCamera()
        {
            // projected to the right and up, so really on the left and down
            PingPlacement place = PingPlacement.Of(0.9f, 0.9f, -500f, Wide);
            Assert.That(place.AtEdge, Is.True);
            Assert.That(place.X, Is.LessThan(0.5f));
            Assert.That(place.Y, Is.GreaterThan(0.47f));
        }

        [TestCase(0.5f, 0.53f, -1f)]
        [TestCase(float.NaN, float.PositiveInfinity, 0f)]
        [TestCase(1e30f, -1e30f, 1f)]
        public void StaysOnTheScreen(float x, float y, float depth)
        {
            PingPlacement place = PingPlacement.Of(x, y, depth, Wide);
            Assert.That(place.AtEdge, Is.True);
            Assert.That(place.X, Is.InRange(0.069f, 0.931f));
            Assert.That(place.Y, Is.InRange(0.139f, 0.801f));
            Assert.That(place.Angle, Is.InRange(-180f, 180f));
        }
    }
}
