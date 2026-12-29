import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import mod from "../../mod.json";
import {format} from "../util/format";
import hud from "./hud.module.scss";
import styles from "./join-requests.module.scss";

interface JoinRequest {
    id: number;
    name: string;
    code: string;
}

// Host only, [] otherwise
const requestsBinding = bindValue<string>(mod.id, 'JoinRequests', '[]');
const approveBinding = bindValue<boolean>(mod.id, 'ApproveJoiners', true);

// The values of the mod's JoinAnswer enum
const REFUSE = 0;
const ALLOW = 1;
const BAN = 2;

// Host only: who wants to join, with the answers. Also when the HUD is collapsed, as they get nothing until then.
export const JoinRequests = () => {
    const {translate} = useLocalization();
    const json = useValue(requestsBinding);
    let requests: JoinRequest[] = [];
    try {
        requests = JSON.parse(json);
    } catch {
        requests = [];
    }

    if (requests.length === 0) {
        return null;
    }

    const answer = (id: number, value: number) => trigger(mod.id, "AnswerJoinRequest", id, value);
    return (
        <div className={styles.layer}>
            {requests.map(request => (
                <div key={request.id} className={styles.request}>
                    <span className={styles.name}>{format(translate("CS2M.UI.JoinRequest.Title"), {NAME: request.name})}</span>
                    <span className={styles.code} title={translate("CS2M.UI.JoinRequest.CodeHint") ?? ""}>{format(translate("CS2M.UI.JoinRequest.Code"), {CODE: request.code})}</span>
                    <button className={styles.allow} onClick={() => answer(request.id, ALLOW)}>{translate("CS2M.UI.JoinRequest.Allow")}</button>
                    <button className={hud.action} onClick={() => answer(request.id, REFUSE)}>{translate("CS2M.UI.JoinRequest.Refuse")}</button>
                    <button className={hud.danger} onClick={() => answer(request.id, BAN)}>{translate("CS2M.UI.Moderation.Ban")}</button>
                </div>
            ))}
        </div>
    );
};

// Host only: whether to ask at all, in the host menu and the HUD
export const ApproveJoiners = () => {
    const {translate} = useLocalization();
    const approve = useValue(approveBinding);
    return (
        <div className={styles.setting}>
            <span className={styles.label}>{translate("CS2M.UI.JoinRequest.Ask")}</span>
            <button className={approve ? styles.allow : hud.action} title={translate("Options.OPTION_DESCRIPTION[CS2M.CS2M.Mod.ModSettings.ApproveJoiners]") ?? ""}
                    onClick={() => trigger(mod.id, "SetApproveJoiners", !approve)}>
                {translate(approve ? "CS2M.UI.JoinRequest.On" : "CS2M.UI.JoinRequest.Off")}
            </button>
        </div>
    );
};
