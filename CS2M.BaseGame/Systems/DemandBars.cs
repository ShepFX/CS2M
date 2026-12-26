using System.Reflection;
using Game.UI.InGame;
using Unity.Entities;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     The demand bars and the happiness icon as CityInfoUISystem shows them. The bars are eased towards the
    ///     simulation's demand over several minutes, so the eased values are synced rather than the demand itself.
    ///     Only the display is changed: the joiner's own demand systems keep their results.
    /// </summary>
    public static class DemandBars
    {
        private static readonly FieldInfo[] Bars =
        {
            Field("m_ResidentialLowDemand", typeof(float)),
            Field("m_ResidentialMediumDemand", typeof(float)),
            Field("m_ResidentialHighDemand", typeof(float)),
            Field("m_CommercialDemand", typeof(float)),
            Field("m_IndustrialDemand", typeof(float)),
            Field("m_OfficeDemand", typeof(float))
        };

        private static readonly FieldInfo Happiness = Field("m_AvgHappiness", typeof(int));

        public static int Count => Bars.Length;

        /// <summary>
        ///     Host: the bars as shown right now, or null when this game version doesn't have them.
        /// </summary>
        public static float[] Read(World world)
        {
            var ui = world.GetExistingSystemManaged<CityInfoUISystem>();
            if (ui == null || System.Array.IndexOf(Bars, null) >= 0)
            {
                return null;
            }

            return System.Array.ConvertAll(Bars, bar => (float)bar.GetValue(ui));
        }

        /// <summary>
        ///     Joiners: shows the host's values. CityInfoUISystem publishes these fields at the start of its update,
        ///     before it works out its own.
        /// </summary>
        public static void Show(World world, float[] demand, int happiness)
        {
            var ui = world.GetExistingSystemManaged<CityInfoUISystem>();
            if (ui == null)
            {
                return;
            }

            Happiness?.SetValue(ui, happiness);
            for (int i = 0; demand != null && i < demand.Length && i < Bars.Length; i++)
            {
                Bars[i]?.SetValue(ui, demand[i]);
            }
        }

        private static FieldInfo Field(string name, System.Type type)
        {
            FieldInfo field = typeof(CityInfoUISystem).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return field?.FieldType == type ? field : null;
        }
    }
}
