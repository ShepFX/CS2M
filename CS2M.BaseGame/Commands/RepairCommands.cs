using CS2M.API.Commands;

namespace CS2M.BaseGame.Commands
{
    /// <summary>
    ///     A joiner whose city has drifted asks for the list of what the host has in the parts that differ.
    ///     Sent by: CityRepairSystem, on the joiner.
    /// </summary>
    public class RepairRequestCommand : CommandBase
    {
        /// <summary>Chosen by the joiner; the answer carries it too.</summary>
        public int Token { get; set; }

        /// <summary>The buckets of <see cref="CityFingerprint" /> that differ.</summary>
        public int[] Buckets { get; set; }
    }

    /// <summary>
    ///     What the host has in those buckets: item i is Names[Name[i]] at X[i], Z[i]. Without Names there is too
    ///     much to list. Every joiner gets it, only the one that asked uses it.
    ///     Sent by: CityRepairSystem (host only).
    /// </summary>
    public class RepairListCommand : CommandBase
    {
        public int Token { get; set; }
        public string[] Names { get; set; }
        public int[] Name { get; set; }
        public float[] X { get; set; }
        public float[] Z { get; set; }
        public float[] Size { get; set; }
        public float[] Height { get; set; }
    }

    /// <summary>
    ///     Asks for everything needed to build the items the joiner doesn't have.
    ///     Sent by: CityRepairSystem, on the joiner.
    /// </summary>
    public class RepairPartsRequestCommand : CommandBase
    {
        /// <summary>The token of the list the items are from.</summary>
        public int Token { get; set; }

        /// <summary>Positions in that list.</summary>
        public int[] Items { get; set; }
    }

    /// <summary>
    ///     A building with the parts that belong to it, as in <see cref="PlaceCommand" /> or <see cref="GrowCommand" />.
    /// </summary>
    public class RepairBuilding
    {
        public bool Grown { get; set; }
        public DefinitionData[] Definitions { get; set; }
    }

    /// <summary>
    ///     The items asked for. Sent by: CityRepairSystem (host only).
    /// </summary>
    public class RepairPartsCommand : CommandBase
    {
        public int Token { get; set; }
        public EdgeData[] Edges { get; set; }
        public EdgeUpgradeData[] Upgrades { get; set; }
        public RepairBuilding[] Buildings { get; set; }
        public AreaData[] Areas { get; set; }

        /// <summary>The kinds (<see cref="FingerprintKind" />) in which something couldn't be sent this way.</summary>
        public int[] Incomplete { get; set; }
    }
}
