using CS2M.API.Commands;

namespace CS2M.BaseGame.Commands
{
    /// <summary>
    ///     A player points out a spot on the map to everyone. The name and colour come from their cursor.
    ///     Sent by: PingSystem, when the player presses the ping key.
    /// </summary>
    public class PingCommand : CommandBase
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
    }
}
