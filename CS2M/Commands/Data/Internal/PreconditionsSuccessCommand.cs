using CS2M.API.Commands;

namespace CS2M.Commands.Data.Internal
{
    public class PreconditionsSuccessCommand : CommandBase
    {
        /// <summary>What the host's game can build (<see cref="CS2M.BaseGame.HostContent" />).</summary>
        public int[] Content { get; set; }

        /// <summary>Shows that the host knows the session's password (PasswordProof). Null without a password.</summary>
        public byte[] PasswordProof { get; set; }
    }
}
