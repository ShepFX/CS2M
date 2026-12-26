using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Colossal.UI.Binding;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Input;
using Game.Rendering;
using Game.UI;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Map pings: the ping key marks the spot under the mouse for everyone in the session. Keeps the active
    ///     pings, gives the UI their labels and edge hints, and moves the camera when a hint is clicked.
    ///     The rings on the ground are drawn by PingOverlaySystem.
    /// </summary>
    public partial class PingSystem : UISystemBase
    {
        public class Ping
        {
            // null for the local player's own
            public CursorSystem.RemoteCursor Player;
            public float3 Position;
            public float Time;

            public Color Color => Player?.Color ?? OwnColor;
            public float Age => UnityEngine.Time.realtimeSinceStartup - Time;
            public float Opacity => math.saturate((Duration - Age) / FadeTime);
        }

        /// <summary>
        ///     The newest ping of each player by sender id, <see cref="Own" /> for the local player's.
        ///     Only touched on the main thread.
        /// </summary>
        public static readonly Dictionary<int, Ping> Active = new Dictionary<int, Ping>();

        /// <summary>
        ///     The ping key, registered with the mod's settings.
        /// </summary>
        public static ProxyAction Key;

        private const int Own = -1;

        // seconds a ping shows, and how many of those it takes to fade out
        private const float Duration = 10f;
        private const float FadeTime = 2f;

        // the host also limits joiners' pings (PeerState.Pings), a little more loosely than this
        private const float MinInterval = 1.5f;

        // the local player's colour in the HUD's player list (#D6FF3F)
        private static readonly Color OwnColor = new Color(0.84f, 1f, 0.247f);

        private readonly List<int> _expired = new List<int>();
        private readonly StringBuilder _json = new StringBuilder();
        private CameraUpdateSystem _cameraUpdateSystem;
        private ValueBinding<string> _pings;
        private string _last = "[]";
        private float _lastSent = float.MinValue;

        public static void OnRemotePing(PingCommand command)
        {
            // still joining, or a player whose cursor (with their name and colour) hasn't arrived
            if (Command.CurrentRole == MultiplayerRole.None ||
                !CursorSystem.Remote.TryGetValue(command.SenderId, out CursorSystem.RemoteCursor player))
            {
                return;
            }

            Add(command.SenderId, player, new float3(command.X, command.Y, command.Z));
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            _cameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
            // [{"id", "n": name, "c": colour, "x", "y": % of the screen, "o": opacity, "e": angle when out of view}]
            AddBinding(_pings = new ValueBinding<string>("CS2M", "Pings", "[]"));
            AddBinding(new TriggerBinding<int>("CS2M", "GoToPing", GoTo));
        }

        protected override void OnUpdate()
        {
            bool playing = Command.CurrentRole != MultiplayerRole.None;
            if (Key != null && Key.shouldBeEnabled != playing)
            {
                Key.shouldBeEnabled = playing;
            }

            if (!playing)
            {
                Active.Clear();
            }
            else if (Key != null && Key.WasPressedThisFrame())
            {
                Send();
            }

            DropExpired();
            string json = Describe();
            if (json != _last)
            {
                _last = json;
                _pings.Update(json);
            }
        }

        private static void Add(int id, CursorSystem.RemoteCursor player, float3 position) =>
            Active[id] = new Ping { Player = player, Position = position, Time = UnityEngine.Time.realtimeSinceStartup };

        private void Send()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            // not while typing in the chat, or with the mouse over a panel or off the map
            if (Presence.InMenu || InputManager.instance.hasInputFieldFocus || !CursorSystem.LocalOnMap ||
                now - _lastSent < MinInterval)
            {
                return;
            }

            _lastSent = now;
            float3 position = CursorSystem.LocalPosition;
            Command.SendToAll?.Invoke(new PingCommand { X = position.x, Y = position.y, Z = position.z });
            Add(Own, null, position);
        }

        private void DropExpired()
        {
            _expired.Clear();
            foreach (KeyValuePair<int, Ping> pair in Active)
            {
                if (pair.Value.Age >= Duration)
                {
                    _expired.Add(pair.Key);
                }
            }

            foreach (int id in _expired)
            {
                Active.Remove(id);
            }
        }

        private string Describe()
        {
            if (Active.Count == 0 || !_cameraUpdateSystem.TryGetViewer(out Viewer viewer))
            {
                return "[]";
            }

            _json.Clear().Append('[');
            foreach (KeyValuePair<int, Ping> pair in Active)
            {
                Ping ping = pair.Value;
                Vector3 view = viewer.camera.WorldToViewportPoint(ping.Position);
                PingPlacement place = PingPlacement.Of(view.x, view.y, view.z, viewer.camera.aspect);
                if (_json.Length > 1)
                {
                    _json.Append(',');
                }

                string name = ping.Player != null ? ping.Player.Name : Command.GetLocalUsername?.Invoke();
                _json.Append("{\"id\":").Append(pair.Key)
                    .Append(",\"n\":\"").Append(CursorUISystem.Escape(name))
                    .Append("\",\"c\":\"#").Append(ColorUtility.ToHtmlStringRGB(ping.Color))
                    .Append("\",\"x\":").Append(CursorUISystem.Pct(place.X))
                    .Append(",\"y\":").Append(CursorUISystem.Pct(place.Y))
                    .Append(",\"o\":").Append(ping.Opacity.ToString("0.##", CultureInfo.InvariantCulture));
                if (place.AtEdge)
                {
                    _json.Append(",\"e\":").Append(place.Angle.ToString("0.#", CultureInfo.InvariantCulture));
                }

                _json.Append('}');
            }

            return _json.Append(']').ToString();
        }

        /// <summary>
        ///     Centres the camera on a ping, keeping its angle and zoom.
        /// </summary>
        private void GoTo(int id)
        {
            CameraFollowSystem.Stop();
            CameraController camera = _cameraUpdateSystem.gamePlayController;
            if (camera == null || !Active.TryGetValue(id, out Ping ping))
            {
                return;
            }

            if (!ReferenceEquals(_cameraUpdateSystem.activeCameraController, camera))
            {
                // was following a citizen or vehicle
                if (_cameraUpdateSystem.orbitCameraController != null)
                {
                    _cameraUpdateSystem.orbitCameraController.followedEntity = Entity.Null;
                }

                _cameraUpdateSystem.activeCameraController = camera;
            }

            camera.pivot = ping.Position;
        }
    }
}
