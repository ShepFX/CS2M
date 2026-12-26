import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import mod from "../../mod.json";
import {format} from "../util/format";
import styles from "./hud.module.scss";

const reconnectingBinding = bindValue<string>(mod.id, 'Reconnecting', '');
const statusBinding = bindValue<string>(mod.id, 'PlayerStatus', 'INACTIVE');

// Joiners only: the connection was lost and the mod is trying to get back in, with a way to stop it.
// Once the host's city downloads or loads, ResyncStatus shows that instead.
export const ReconnectStatus = () => {
    const {translate} = useLocalization();
    const attempt = useValue(reconnectingBinding);
    const status = useValue(statusBinding);
    if (!attempt || status === "DOWNLOADING_MAP" || status === "LOADING_MAP") {
        return null;
    }

    return (
        <div className={styles.noticeBox}>
            <span>{format(translate("CS2M.UI.Reconnect.Status"), {N: attempt})}</span>
            <button className={styles.action} onClick={() => trigger(mod.id, "CancelReconnect")}>{translate("CS2M.UI.Reconnect.Cancel")}</button>
        </div>
    );
};
