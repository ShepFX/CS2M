using System.Collections.Generic;
using System.Linq;
using Colossal.PSI.Common;
using CS2M.Util;

namespace CS2M.Mods
{
    public static class DlcCompat
    {
        public static List<int> RequiredDLCsForSync =>
            GetDlcSupport().Where(dlc => !dlc.ClientSide).Select(dlc => dlc.DlcId.id).ToList();

        private static string GetName(IDlc dlc)
        {
            // The backend name comes from the store the game was bought in, which may not give one
            string name = string.IsNullOrEmpty(dlc.backendName) ? dlc.internalName : dlc.backendName;
            return (name ?? dlc.id.id.ToString()).Replace("Cities: Skylines II - ", "");
        }

        public static IEnumerable<ModSupportStatus> GetDlcSupport()
        {
            // The game asks every platform it runs with (the store and Paradox), so a DLC can come up twice.
            // One the game itself doesn't know has no valid id and adds nothing to a city.
            var seen = new HashSet<int>();
            foreach (IDlc dlc in PlatformManager.instance.EnumerateDLCs())
            {
                if (PlatformManager.instance.IsDlcOwned(dlc) && !(dlc.id == DlcId.Invalid) && seen.Add(dlc.id.id))
                {
                    yield return new ModSupportStatus("DLC: " + GetName(dlc), dlc.id, ModSupportType.Supported,
                        CompatRules.IsMusicPack(dlc.internalName));
                }
            }
        }

        public static string GetDisplayName(DlcId id)
        {
            foreach (IDlc dlc in PlatformManager.instance.EnumerateDLCs())
            {
                if (dlc.id == id)
                {
                    return GetName(dlc);
                }
            }

            return PlatformManager.instance.GetDlcName(id);
        }
    }
}
