using CS2M.API.Commands;

namespace CS2M.BaseGame.Commands
{
    /// <summary>
    ///     One warning icon on a building, junction or segment.
    /// </summary>
    public class AlertData
    {
        public NetRef Owner { get; set; }

        /// <summary>Which of <see cref="AlertsCommand.Icons" /> it shows.</summary>
        public int Icon { get; set; }
        public byte Priority { get; set; }

        /// <summary>Shown at the owner's secondary location (IconFlags.SecondaryLocation).</summary>
        public bool Secondary { get; set; }

        /// <summary>Only when the icon isn't at its owner's usual place.</summary>
        public float[] Location { get; set; }
    }

    /// <summary>
    ///     The host's warning icons: what changed, or from time to time all of them, in parts.
    ///     Sent by: AlertSyncSystem (host only).
    /// </summary>
    public class AlertsCommand : CommandBase
    {
        /// <summary>Prefab names of the icons used in this command.</summary>
        public string[] Icons { get; set; }
        public AlertData[] Added { get; set; }
        public AlertData[] Removed { get; set; }

        /// <summary>Added belongs to a complete list; First and Last mark its first and last part.</summary>
        public bool Complete { get; set; }
        public bool First { get; set; }
        public bool Last { get; set; }
    }
}
