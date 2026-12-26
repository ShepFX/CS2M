using CS2M.API.Commands;

namespace CS2M.BaseGame.Commands
{
    /// <summary>
    ///     The state of one burning, damaged or destroyed building or tree on the host.
    /// </summary>
    public class HazardData
    {
        public NetRef Target { get; set; }

        /// <summary>
        ///     The host's number for the event behind it (this fire, that storm); 0 for none. Only used to tell
        ///     events apart.
        /// </summary>
        public long Event { get; set; }

        public string EventPrefab { get; set; }

        /// <summary>How strongly it burns (0 to 100), or -1 when it doesn't.</summary>
        public float Fire { get; set; }

        /// <summary>The fire has been reported, so fire engines are called.</summary>
        public bool Reported { get; set; }

        /// <summary>Damage by weather and collapse, by fire and by water, each 0 to 1. Null for none.</summary>
        public float[] Damage { get; set; }

        public bool Destroyed { get; set; }

        /// <summary>How much of the ruin has been cleared, 0 to 1; -1 while it is still collapsing.</summary>
        public float Cleared { get; set; }
    }

    /// <summary>
    ///     Fires, damage and ruins on the host: what changed, and in turn everything that burns or lies in ruins,
    ///     from the command with First to the one with Last. What a joiner still has burning and wasn't in there is out.
    ///     Sent by: HazardSyncSystem (host only).
    /// </summary>
    public class HazardsCommand : CommandBase
    {
        public HazardData[] Things { get; set; }
        public bool First { get; set; }
        public bool Last { get; set; }
    }

    /// <summary>
    ///     A storm, tornado or hail shower. Start and End are simulation frames from now, negative for the past.
    /// </summary>
    public class WeatherData
    {
        public long Event { get; set; }
        public string Prefab { get; set; }
        public int Start { get; set; }
        public int End { get; set; }
        public float[] Position { get; set; }
        public float[] Hotspot { get; set; }
        public float[] Velocity { get; set; }
        public float Radius { get; set; }
        public float HotspotRadius { get; set; }
        public float Intensity { get; set; }
    }

    /// <summary>
    ///     A tsunami or other change of the water level, with times as in <see cref="WeatherData" />.
    /// </summary>
    public class WaveData
    {
        public long Event { get; set; }
        public string Prefab { get; set; }
        public int Start { get; set; }
        public int End { get; set; }
        public float MaxIntensity { get; set; }
        public float DangerHeight { get; set; }
        public float[] Direction { get; set; }
    }

    /// <summary>
    ///     Every storm and wave on the host now, and how long it hasn't rained (the forest fire risk).
    ///     Sent by: DisasterSyncSystem (host only).
    /// </summary>
    public class DisastersCommand : CommandBase
    {
        public WeatherData[] Weather { get; set; }
        public WaveData[] Waves { get; set; }
        public float DaysWithoutRain { get; set; }
    }

    /// <summary>
    ///     A player rebuilt destroyed buildings with the Rebuild button. Sent by: RebuildCaptureSystem.
    /// </summary>
    public class RebuildCommand : CommandBase
    {
        public NetRef[] Buildings { get; set; }
    }
}
