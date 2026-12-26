using System;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     Where a player's camera looks: the point on the ground it turns around, its angle and its distance.
    ///     Plain numbers, so the smoothing can be tested without the game.
    /// </summary>
    public struct CameraPose
    {
        // sane limits for a camera; the game clamps further to what it allows
        private const float MinZoom = 1f;
        private const float MaxZoom = 100000f;

        public float X, Y, Z;
        // degrees
        public float Yaw, Pitch;
        public float Zoom;

        /// <summary>
        ///     A pose received from another player, limited to usable values. False when there is none.
        /// </summary>
        public static bool TryRead(float x, float y, float z, float yaw, float pitch, float zoom, out CameraPose pose)
        {
            pose = default;
            if (!Inbound.Finite(x) || !Inbound.Finite(y) || !Inbound.Finite(z) || !Inbound.Finite(yaw) ||
                !Inbound.Finite(pitch) || !Inbound.Finite(zoom) || zoom <= 0f)
            {
                return false;
            }

            pose = new CameraPose
            {
                X = Inbound.Clamp(x, -Inbound.MapExtent, Inbound.MapExtent),
                Y = Inbound.Clamp(y, -Inbound.HeightExtent, Inbound.HeightExtent),
                Z = Inbound.Clamp(z, -Inbound.MapExtent, Inbound.MapExtent),
                Yaw = Wrap(yaw),
                Pitch = Inbound.Clamp(Wrap(pitch), -90f, 90f),
                Zoom = Inbound.Clamp(zoom, MinZoom, MaxZoom)
            };
            return true;
        }

        /// <summary>
        ///     Whether the view differs enough from <paramref name="other" /> to be worth sending. Distances
        ///     count relative to the zoom: a metre is a lot close up and nothing from far away.
        /// </summary>
        public bool Differs(CameraPose other)
        {
            float dx = X - other.X, dy = Y - other.Y, dz = Z - other.Z;
            float step = Math.Max(Zoom, MinZoom) * 0.001f;
            return dx * dx + dy * dy + dz * dz > step * step || Math.Abs(Zoom - other.Zoom) > step ||
                   Math.Abs(Wrap(Yaw - other.Yaw)) > 0.05f || Math.Abs(Wrap(Pitch - other.Pitch)) > 0.05f;
        }

        /// <summary>
        ///     An angle in degrees as -180 to 180.
        /// </summary>
        public static float Wrap(float degrees)
        {
            degrees %= 360f;
            return degrees > 180f ? degrees - 360f : degrees < -180f ? degrees + 360f : degrees;
        }
    }

    /// <summary>
    ///     Moves a camera smoothly after poses that arrive about 20 times a second. A critically damped spring:
    ///     unlike easing by a fixed share of the gap, its speed doesn't jump with every update that arrives.
    /// </summary>
    public class CameraGlide
    {
        // seconds it trails behind the target
        private const float SmoothTime = 0.12f;
        // further than this many times the zoom is a jump to another place, not a movement
        private const float JumpZooms = 20f;

        private CameraPose _pose;
        private float _vx, _vy, _vz, _vYaw, _vPitch, _vZoom;

        public CameraPose Pose => _pose;

        /// <summary>
        ///     Goes straight to a pose.
        /// </summary>
        public void Jump(CameraPose target)
        {
            _pose = target;
            _vx = _vy = _vz = _vYaw = _vPitch = _vZoom = 0f;
        }

        public CameraPose Step(CameraPose target, float seconds)
        {
            float dx = target.X - _pose.X, dz = target.Z - _pose.Z;
            float far = Math.Max(_pose.Zoom, target.Zoom) * JumpZooms;
            if (dx * dx + dz * dz > far * far)
            {
                Jump(target);
                return _pose;
            }

            _pose.X = Damp(_pose.X, target.X, ref _vx, seconds);
            _pose.Y = Damp(_pose.Y, target.Y, ref _vy, seconds);
            _pose.Z = Damp(_pose.Z, target.Z, ref _vz, seconds);
            // the short way round
            _pose.Yaw = CameraPose.Wrap(Damp(_pose.Yaw, _pose.Yaw + CameraPose.Wrap(target.Yaw - _pose.Yaw), ref _vYaw, seconds));
            _pose.Pitch = Damp(_pose.Pitch, target.Pitch, ref _vPitch, seconds);
            // zoom steps are proportional, so it glides on a log scale
            _pose.Zoom = (float)Math.Exp(Damp((float)Math.Log(_pose.Zoom), (float)Math.Log(target.Zoom), ref _vZoom, seconds));
            return _pose;
        }

        // the exact solution for a critically damped spring, so any frame rate gives the same path
        private static float Damp(float current, float target, ref float velocity, float seconds)
        {
            const float omega = 2f / SmoothTime;
            float decay = (float)Math.Exp(-omega * seconds);
            float gap = current - target;
            float drive = (velocity + omega * gap) * seconds;
            velocity = (velocity - omega * drive) * decay;
            return target + (gap + drive) * decay;
        }
    }
}
