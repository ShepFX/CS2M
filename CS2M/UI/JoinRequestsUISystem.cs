using System.Text;
using Colossal.UI.Binding;
using CS2M.API.Networking;
using CS2M.Mods;
using CS2M.Networking;
using CS2M.Settings;
using Game.UI;

namespace CS2M.UI
{
    /// <summary>
    ///     Host: the players waiting to be let in, and whether to ask at all. Joiner: the code to compare with the
    ///     host's while waiting.
    /// </summary>
    public partial class JoinRequestsUISystem : UISystemBase
    {
        // [{"id": 1, "name": "Ann", "code": "K7Q-F2M"}], "[]" unless hosting
        private ValueBinding<string> _requests;
        private ValueBinding<bool> _approve;
        private ValueBinding<string> _code;

        private static ModSettings Settings => Mod.Instance?.Settings;

        protected override void OnCreate()
        {
            base.OnCreate();
            AddBinding(_requests = new ValueBinding<string>(Mod.Name, "JoinRequests", "[]"));
            AddBinding(_approve = new ValueBinding<bool>(Mod.Name, "ApproveJoiners", Settings?.ApproveJoiners ?? true));
            AddBinding(_code = new ValueBinding<string>(Mod.Name, "JoinCode", ""));
            AddBinding(new TriggerBinding<int, int>(Mod.Name, "AnswerJoinRequest",
                (id, answer) => NetworkInterface.Instance.AnswerJoinRequest(id, (JoinAnswer)answer)));
            AddBinding(new TriggerBinding(Mod.Name, "CancelJoin", () => NetworkInterface.Instance.LocalPlayer.CancelJoin()));
            AddBinding(new TriggerBinding<bool>(Mod.Name, "SetApproveJoiners", approve =>
            {
                if (Settings != null)
                {
                    Settings.ApproveJoiners = approve;
                    Settings.ApplyAndSave();
                }
            }));
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();

            string requests = ToJson();
            if (requests != _requests.value)
            {
                _requests.Update(requests);
            }

            // Also changed in the game's options
            bool approve = Settings?.ApproveJoiners ?? true;
            if (approve != _approve.value)
            {
                _approve.Update(approve);
            }

            string code = NetworkInterface.Instance.LocalPlayer.JoinCode;
            if (code != _code.value)
            {
                _code.Update(code);
            }
        }

        private static string ToJson()
        {
            NetworkInterface network = NetworkInterface.Instance;
            if (network.LocalPlayer.PlayerType != PlayerType.SERVER || network.JoinRequests.Count == 0)
            {
                return "[]";
            }

            var json = new StringBuilder("[");
            foreach (JoinRequest request in network.JoinRequests)
            {
                json.Append(json.Length > 1 ? "," : "").Append("{\"id\":").Append(request.Id)
                    .Append(",\"name\":").Append(EnabledMods.JsonString(request.Username))
                    .Append(",\"code\":").Append(EnabledMods.JsonString(request.State.Link.Code)).Append('}');
            }

            return json.Append(']').ToString();
        }
    }
}
