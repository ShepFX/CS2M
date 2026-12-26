using System.Linq;
using Colossal.UI.Binding;
using Game.UI;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Gives the HUD what differs from the host's city: a JSON array by <see cref="FingerprintKind" />, "[]"
    ///     while in sync or after the player put the warning away.
    /// </summary>
    public partial class DesyncUISystem : UISystemBase
    {
        private ValueBinding<string> _drift;
        private int _version = -1;
        // differences when the player put the warning away; it comes back once there are twice as many
        private int _dismissedAt;

        protected override void OnCreate()
        {
            base.OnCreate();
            AddBinding(_drift = new ValueBinding<string>("CS2M", "Drift", "[]"));
            AddBinding(new TriggerBinding("CS2M", "DismissDrift", () =>
            {
                _dismissedAt = DesyncSystem.Drift.Sum();
                _version = -1;
            }));
        }

        protected override void OnUpdate()
        {
            if (_version == DesyncSystem.Version)
            {
                return;
            }

            _version = DesyncSystem.Version;
            int total = DesyncSystem.Drift.Sum();
            if (total == 0)
            {
                _dismissedAt = 0;
            }

            bool show = total > 0 && (_dismissedAt == 0 || total >= _dismissedAt * 2);
            string json = show ? "[" + string.Join(",", DesyncSystem.Drift) + "]" : "[]";
            if (json != _drift.value)
            {
                _drift.Update(json);
            }
        }
    }
}
