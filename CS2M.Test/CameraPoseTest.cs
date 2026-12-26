using System;
using CS2M.BaseGame;
using NUnit.Framework;

namespace CS2M.Test
{
    public class CameraPoseTest
    {
        private static CameraPose At(float x, float yaw = 0f, float zoom = 500f) =>
            new CameraPose { X = x, Yaw = yaw, Pitch = 45f, Zoom = zoom };

        [Test]
        public void RefusesUnusableAndLimitsTheRest()
        {
            Assert.That(CameraPose.TryRead(0, 0, 0, 0, 0, 0, out _), Is.False);
            Assert.That(CameraPose.TryRead(float.NaN, 0, 0, 0, 0, 100, out _), Is.False);
            Assert.That(CameraPose.TryRead(0, 0, 0, float.PositiveInfinity, 0, 100, out _), Is.False);
            Assert.That(CameraPose.TryRead(1e9f, 0, 0, 725f, 400f, 1e9f, out CameraPose pose), Is.True);
            Assert.That(pose.X, Is.EqualTo(15000f));
            Assert.That(pose.Yaw, Is.EqualTo(5f).Within(0.01f));
            Assert.That(pose.Pitch, Is.EqualTo(40f).Within(0.01f));
            Assert.That(pose.Zoom, Is.LessThan(1e6f));
        }

        [Test]
        public void ReachesTheTargetAtAnyFrameRate()
        {
            foreach (int fps in new[] { 15, 60, 240 })
            {
                var glide = new CameraGlide();
                glide.Jump(At(0f, 0f, 500f));
                for (int i = 0; i < fps; i++)
                {
                    glide.Step(At(300f, 90f, 2000f), 1f / fps);
                }

                Assert.That(glide.Pose.X, Is.EqualTo(300f).Within(0.5f));
                Assert.That(glide.Pose.Yaw, Is.EqualTo(90f).Within(0.5f));
                Assert.That(glide.Pose.Zoom, Is.EqualTo(2000f).Within(5f));
            }
        }

        [Test]
        public void TurnsTheShortWayRound()
        {
            var glide = new CameraGlide();
            glide.Jump(At(0f, 170f));
            for (int i = 0; i < 60; i++)
            {
                Assert.That(Math.Abs(glide.Step(At(0f, -170f), 1f / 60).Yaw), Is.GreaterThanOrEqualTo(169.9f));
            }
        }

        [Test]
        public void MovesEvenlyBetweenUpdates()
        {
            // someone panning at 1000 m/s, heard 20 times a second, drawn at 60 fps
            var glide = new CameraGlide();
            glide.Jump(At(0f));
            float last = 0f, slowest = float.MaxValue, fastest = 0f;
            for (int frame = 0; frame < 120; frame++)
            {
                float x = glide.Step(At(frame / 3 * 50f), 1f / 60).X;
                if (frame > 60)
                {
                    slowest = Math.Min(slowest, x - last);
                    fastest = Math.Max(fastest, x - last);
                }

                last = x;
            }

            Assert.That(fastest / slowest, Is.LessThan(1.5f));
        }

        [Test]
        public void JumpsWhenTheOtherPlayerDoes()
        {
            var glide = new CameraGlide();
            glide.Jump(At(-7000f, 0f, 100f));
            Assert.That(glide.Step(At(7000f, 0f, 100f), 1f / 60).X, Is.EqualTo(7000f));
        }

        [Test]
        public void SendsOnlyVisibleChanges()
        {
            Assert.That(At(0f, 180f).Differs(At(0f, -180f)), Is.False);
            Assert.That(At(0f, 0f, 5000f).Differs(At(1f, 0f, 5000f)), Is.False);
            Assert.That(At(0f, 0f, 50f).Differs(At(1f, 0f, 50f)), Is.True);
            Assert.That(At(0f).Differs(At(0f, 1f)), Is.True);
        }
    }
}
