using System.Linq;
using System.Text;
using Colossal.UI.Binding;
using CS2M.API.Networking;
using CS2M.BaseGame;
using CS2M.Networking;
using CS2M.Settings;
using Game.UI;

namespace CS2M.UI
{
    /// <summary>
    ///     Host: what each player may do, and what new joiners may, for the player list. Joiner: the short message
    ///     when something is blocked.
    /// </summary>
    public partial class PermissionsUISystem : UISystemBase
    {
        private const float NoticeSeconds = 4f;
        private const float RefreshSeconds = 0.2f;

        // In the panel, new joiners are "player 0" (the host's own id, which has no permissions of its own)
        private const int NewJoiners = NetworkInterface.HostPlayerId;

        // {"0": what new joiners may do, "<player id>": what that player may do}, "{}" unless hosting
        private ValueBinding<string> _permissions;

        // the Permission that was just blocked, or empty
        private ValueBinding<string> _blocked;

        private int _seenBlocked;
        private float _noticeUntil;
        private float _nextRefresh;

        protected override void OnCreate()
        {
            base.OnCreate();
            AddBinding(_permissions = new ValueBinding<string>(Mod.Name, "Permissions", "{}"));
            AddBinding(_blocked = new ValueBinding<string>(Mod.Name, "PermissionBlocked", ""));
            AddBinding(new TriggerBinding<int, int, bool>(Mod.Name, "SetPermission", SetPermission));
            ModSettings settings = Mod.Instance?.Settings;
            if (settings != null)
            {
                NetworkInterface.Instance.Permissions.Default = Permission.All & ~(Permission)settings.DeniedToNewJoiners;
            }
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now >= _nextRefresh)
            {
                _nextRefresh = now + RefreshSeconds;
                string json = ToJson();
                if (json != _permissions.value)
                {
                    _permissions.Update(json);
                }
            }

            if (_seenBlocked != Permissions.BlockedCount)
            {
                _seenBlocked = Permissions.BlockedCount;
                _noticeUntil = now + NoticeSeconds;
                // the one that says it best when any of several would do
                _blocked.Update(Permissions.Split(Permissions.LastBlocked).Last().ToString());
            }
            else if (_blocked.value.Length > 0 && now > _noticeUntil)
            {
                _blocked.Update("");
            }
        }

        private static string ToJson()
        {
            NetworkInterface network = NetworkInterface.Instance;
            if (network.LocalPlayer.PlayerType != PlayerType.SERVER)
            {
                return "{}";
            }

            var json = new StringBuilder();
            json.Append("{\"").Append(NewJoiners).Append("\":").Append((int)network.Permissions.Default);
            foreach (RemotePlayer player in network.PlayerListConnected.OfType<RemotePlayer>())
            {
                json.Append(",\"").Append(player.PlayerId).Append("\":").Append((int)network.Permissions.Get(player.Identity));
            }

            return json.Append('}').ToString();
        }

        private void SetPermission(int playerId, int permission, bool allowed)
        {
            NetworkInterface network = NetworkInterface.Instance;
            Permission changed = (Permission)permission & Permission.All;
            if (network.LocalPlayer.PlayerType != PlayerType.SERVER || changed == Permission.None)
            {
                return;
            }

            _nextRefresh = 0f;
            if (playerId != NewJoiners)
            {
                network.SetPermission(playerId, changed, allowed);
                return;
            }

            Permission joiners = network.Permissions.Default;
            network.Permissions.Default = allowed ? joiners | changed : joiners & ~changed;
            ModSettings settings = Mod.Instance?.Settings;
            if (settings != null)
            {
                settings.DeniedToNewJoiners = (int)(Permission.All & ~network.Permissions.Default);
                settings.ApplyAndSave();
            }
        }
    }
}
