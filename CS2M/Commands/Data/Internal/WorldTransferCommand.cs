using CS2M.API.Commands;

namespace CS2M.Commands.Data.Internal
{
    /// <summary>
    ///     World transfer command contains slices of the save game transferred from server to client. The slices of
    ///     one save travel over several channels at once (see WorldUpload), so they can arrive in any order.
    /// </summary>
    public class WorldTransferCommand : CommandBase
    {
        /// <summary>
        ///     The save game this slice belongs to: goes up with every save the host sends.
        /// </summary>
        public int Transfer { get; set; }

        /// <summary>
        ///     The size of the whole save game.
        /// </summary>
        public int TotalBytes { get; set; }

        /// <summary>
        ///     Where in the save game this slice starts.
        /// </summary>
        public int Offset { get; set; }

        /// <summary>
        ///     The data of the save game slice in this packet.
        /// </summary>
        public byte[] WorldSlice { get; set; }
    }
}
