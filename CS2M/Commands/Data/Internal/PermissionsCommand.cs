using CS2M.API.Commands;

namespace CS2M.Commands.Data.Internal
{
    /// <summary>
    ///     Host to one joiner: what that player may do (<see cref="CS2M.BaseGame.Permission" />). Sent when they
    ///     join, when the host changes it, and when the host refused something they sent.
    /// </summary>
    public class PermissionsCommand : CommandBase
    {
        public int Allowed { get; set; }

        /// <summary>Set when a change was refused: the permission it needed. That change is only in their game.</summary>
        public int Refused { get; set; }
    }
}
