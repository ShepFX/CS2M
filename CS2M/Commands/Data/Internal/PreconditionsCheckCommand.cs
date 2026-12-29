namespace CS2M.Commands.Data.Internal
{
    public class PreconditionsCheckCommand : PreconditionsDataCommand
    {
        /// <summary>
        ///     The username this user will be playing as, important
        ///     as the server will keep track of this user.
        /// </summary>
        public string Username { get; set; }

        /// <summary>
        ///     Shows that the player typed a password and which, without
        ///     containing it (PasswordProof). Null without a password.
        /// </summary>
        public byte[] PasswordProof { get; set; }

        /// <summary>
        ///     The public key of the player's install (PlayerIdentity).
        /// </summary>
        public byte[] PlayerKey { get; set; }

        /// <summary>
        ///     Shows that the player has the key that goes with it.
        /// </summary>
        public byte[] PlayerSignature { get; set; }
    }
}
