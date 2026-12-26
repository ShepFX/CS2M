using CS2M.API.Commands;

namespace CS2M.BaseGame.Commands
{
    /// <summary>
    ///     The host's <see cref="CityFingerprint" />, for joiners to compare with their own. It must travel on the
    ///     same ordered channel as world edits, so that every edit it includes has arrived before it.
    ///     Sent by: DesyncSystem, every few seconds (host only).
    /// </summary>
    public class FingerprintCommand : CommandBase
    {
        public int[] Counts { get; set; }
        public long[] SumX { get; set; }
        public long[] SumZ { get; set; }
    }

    /// <summary>
    ///     Tells the host whether a joiner's city has drifted from the host's.
    ///     Sent by: DesyncSystem, on the joiner, when that changes.
    /// </summary>
    public class DesyncReportCommand : CommandBase
    {
        /// <summary>The joiner's name, set by the host from the connection.</summary>
        public string Username { get; set; }

        /// <summary>Differences by <see cref="FingerprintKind" />; all 0 when the city matches again.</summary>
        public int[] Differences { get; set; }
    }
}
