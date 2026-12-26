using Game;
using Game.Rendering;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Draws a ring on the ground at each ping, with a second one spreading out from it.
    ///     Runs just before the game's OverlayRenderSystem, like CursorOverlaySystem.
    /// </summary>
    public partial class PingOverlaySystem : GameSystemBase
    {
        private const float WaveSeconds = 1.2f;

        private OverlayRenderSystem _overlayRenderSystem;
        private CameraUpdateSystem _cameraUpdateSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            _overlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            _cameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
        }

        protected override void OnUpdate()
        {
            if (PingSystem.Active.Count == 0)
            {
                return;
            }

            float3 cameraPosition = _cameraUpdateSystem.TryGetViewer(out Viewer viewer) ? viewer.position : float3.zero;
            OverlayRenderSystem.Buffer buffer = _overlayRenderSystem.GetBuffer(out JobHandle dependencies);
            dependencies.Complete();
            foreach (PingSystem.Ping ping in PingSystem.Active.Values)
            {
                // grow with distance so the rings stay visible when zoomed out
                float diameter = math.clamp(math.distance(cameraPosition, ping.Position) * 0.04f, 8f, 350f);
                Draw(buffer, ping, diameter, 1f, 0.25f);
                float wave = math.frac(ping.Age / WaveSeconds);
                Draw(buffer, ping, diameter * (1f + 2f * wave), 1f - wave, 0f);
            }

            _overlayRenderSystem.AddBufferWriter(default);
        }

        private static void Draw(OverlayRenderSystem.Buffer buffer, PingSystem.Ping ping, float diameter, float line, float inside)
        {
            Color outline = ping.Color;
            Color fill = outline;
            outline.a = line * ping.Opacity;
            fill.a = inside * ping.Opacity;
            buffer.DrawCircle(outline, fill, diameter * 0.1f, OverlayRenderSystem.StyleFlags.Projected,
                new float2(0f, 1f), ping.Position, diameter);
        }
    }
}
