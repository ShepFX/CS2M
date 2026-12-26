using CS2M.API.Commands;
using Game;
using Game.Input;
using Game.Rendering;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Keeps the local camera on what another player sees (their position, angle and zoom, which come with
    ///     their cursor). Ends when the local player moves the camera, opens a menu or another camera (photo mode,
    ///     following a citizen), or when the other player leaves.
    ///     Runs just before the game's CameraUpdateSystem, which clamps the pose and applies it in the same frame.
    /// </summary>
    public partial class CameraFollowSystem : GameSystemBase
    {
        public const int Nobody = -1;

        /// <summary>
        ///     The id of the player being followed, or <see cref="Nobody" />. The host is 0.
        /// </summary>
        public static int Following { get; private set; } = Nobody;

        private readonly CameraGlide _glide = new CameraGlide();
        private CameraUpdateSystem _cameraUpdateSystem;
        // the player the camera is on now; Following is only the wish until the next update
        private int _current = Nobody;
        // the camera whose edge scrolling is switched off while following, and what it was before
        private CameraController _held;
        private bool _edgeScrolling;

        public static void Follow(int playerId) =>
            Following = CursorSystem.Remote.ContainsKey(playerId) ? playerId : Nobody;

        public static void Stop() => Following = Nobody;

        protected override void OnCreate()
        {
            base.OnCreate();
            _cameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
        }

        protected override void OnDestroy()
        {
            Stop();
            Release();
            base.OnDestroy();
        }

        protected override void OnUpdate()
        {
            if (Following == Nobody)
            {
                Release();
                return;
            }

            CameraController camera = _cameraUpdateSystem.gamePlayController;
            if (Command.CurrentRole == MultiplayerRole.None || Presence.InMenu || camera == null ||
                !CursorSystem.Remote.TryGetValue(Following, out CursorSystem.RemoteCursor player))
            {
                Stop();
                Release();
                return;
            }

            if (!player.HasCamera)
            {
                // nothing received yet: leave the camera to the local player until then
                Release();
                return;
            }

            if (_current != Following)
            {
                Begin(camera, player.Camera);
            }
            else if (!ReferenceEquals(_cameraUpdateSystem.activeCameraController, camera) || Moved(camera))
            {
                Stop();
                Release();
                return;
            }

            CameraPose pose = _glide.Step(player.Camera, UnityEngine.Time.unscaledDeltaTime);
            camera.pivot = new float3(pose.X, pose.Y, pose.Z);
            camera.angle = new float2(pose.Yaw, pose.Pitch);
            camera.zoom = math.clamp(pose.Zoom, camera.zoomRange.min, camera.zoomRange.max);
        }

        private void Begin(CameraController camera, CameraPose target)
        {
            if (!ReferenceEquals(_cameraUpdateSystem.activeCameraController, camera))
            {
                // was following a citizen or vehicle
                if (_cameraUpdateSystem.orbitCameraController != null)
                {
                    _cameraUpdateSystem.orbitCameraController.followedEntity = Entity.Null;
                }

                _cameraUpdateSystem.activeCameraController = camera;
            }

            if (_held == null)
            {
                // the mouse at the screen edge must not pull the camera away. The camera's inputEnabled does
                // nothing in the game, so real input ends the following instead (Moved).
                _held = camera;
                _edgeScrolling = camera.edgeScrolling;
                camera.edgeScrolling = false;
            }

            _current = Following;
            _glide.Jump(target);
        }

        // move, rotate or zoom pressed. The game blocks these actions while the mouse is over a panel, so
        // scrolling a list doesn't count.
        private static bool Moved(CameraController camera)
        {
            foreach (ProxyAction action in camera.inputActions)
            {
                if (action.IsInProgress())
                {
                    return true;
                }
            }

            return false;
        }

        private void Release()
        {
            _current = Nobody;
            if (_held != null)
            {
                _held.edgeScrolling = _edgeScrolling;
            }

            _held = null;
        }
    }
}
