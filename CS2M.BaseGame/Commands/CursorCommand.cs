using CS2M.API.Commands;

namespace CS2M.BaseGame.Commands
{
    /// <summary>
    ///     Where a player's mouse points on the map, so other players can see their cursor, and what their camera
    ///     looks at, so others can follow it.
    ///     Sent by: CursorSystem, up to 20 times a second while the cursor or the camera moves.
    /// </summary>
    public class CursorCommand : CommandBase
    {
        public string Username { get; set; }

        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }

        /// <summary>
        ///     What the player is doing ("zoning", "roads", ...), or empty.
        /// </summary>
        public string Activity { get; set; }

        /// <summary>
        ///     False when the mouse is over the UI or off the map.
        /// </summary>
        public bool OnMap { get; set; }

        /// <summary>
        ///     The camera (<see cref="CameraPose" />). A zoom of 0 means it isn't known.
        /// </summary>
        public float CameraX { get; set; }
        public float CameraY { get; set; }
        public float CameraZ { get; set; }
        public float CameraYaw { get; set; }
        public float CameraPitch { get; set; }
        public float CameraZoom { get; set; }
    }
}
