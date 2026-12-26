using System;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     Where a ping shows on the screen: at its spot, or as a hint near the edge, pointing to it, when it's out
    ///     of view. Plain numbers, so it can be tested without the game.
    /// </summary>
    public struct PingPlacement
    {
        // out of view starts a little inside the screen, where the game's top and bottom bars are
        private const float ViewLeft = 0.02f, ViewRight = 0.98f, ViewTop = 0.06f, ViewBottom = 0.9f;

        // hints stay on this rectangle, clear of those bars
        private const float HintLeft = 0.07f, HintRight = 0.93f, HintTop = 0.14f, HintBottom = 0.8f;

        /// <summary>
        ///     Position as a fraction of the screen, from the top left.
        /// </summary>
        public float X, Y;

        /// <summary>
        ///     True when the ping is out of view and this is the hint's position.
        /// </summary>
        public bool AtEdge;

        /// <summary>
        ///     Direction from the hint to the ping, in degrees clockwise from the right. 0 when it's in view.
        /// </summary>
        public float Angle;

        /// <param name="x">Viewport position from the left (Camera.WorldToViewportPoint)</param>
        /// <param name="y">Viewport position from the bottom</param>
        /// <param name="depth">Distance in front of the camera; negative is behind it</param>
        /// <param name="aspect">Screen width divided by its height</param>
        public static PingPlacement Of(float x, float y, float depth, float aspect)
        {
            y = 1f - y;
            if (depth > 0f && x >= ViewLeft && x <= ViewRight && y >= ViewTop && y <= ViewBottom)
            {
                return new PingPlacement { X = x, Y = y };
            }

            const float centreX = (HintLeft + HintRight) / 2f, centreY = (HintTop + HintBottom) / 2f;
            float dx = x - centreX, dy = y - centreY;
            if (depth <= 0f)
            {
                // the projection mirrors what is behind the camera
                dx = -dx;
                dy = -dy;
            }

            if (!Inbound.Finite(dx) || !Inbound.Finite(dy) || (dx == 0f && dy == 0f))
            {
                // straight behind, or level with the camera: any direction will do
                dx = 0f;
                dy = 1f;
            }

            // from the centre towards the ping, until the first side of the rectangle
            float reach = Math.Min((HintRight - centreX) / Math.Max(Math.Abs(dx), 1e-9f),
                (HintBottom - centreY) / Math.Max(Math.Abs(dy), 1e-9f));
            return new PingPlacement
            {
                X = centreX + dx * reach,
                Y = centreY + dy * reach,
                AtEdge = true,
                Angle = (float)(Math.Atan2(dy, dx * aspect) * 180.0 / Math.PI)
            };
        }
    }
}
