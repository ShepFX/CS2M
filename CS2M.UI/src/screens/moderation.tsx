import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import {useState} from "react";
import mod from "../../mod.json";
import styles from "./hud.module.scss";
import {format} from "../util/format";
import {PlayerPermissions} from "./permissions";

const isHostBinding = bindValue<boolean>(mod.id, 'IsHost', false);
const banCountBinding = bindValue<number>(mod.id, 'BanCount', 0);
const noticeBinding = bindValue<string>(mod.id, 'DisconnectNotice', '');

// Host only: kick or ban one player from their row in the HUD. Ban asks to confirm first.
export const PlayerActions = ({id, name}: {id: number, name: string}) => {
    const {translate} = useLocalization();
    const isHost = useValue(isHostBinding);
    const [open, setOpen] = useState(false);
    const [confirmBan, setConfirmBan] = useState(false);
    const [permissions, setPermissions] = useState(false);
    if (!isHost) {
        return null;
    }

    const close = () => { setOpen(false); setConfirmBan(false); setPermissions(false); };
    const kick = (ban: boolean) => { trigger(mod.id, "KickPlayer", id, ban); close(); };

    if (!open) {
        return <button className={styles.more} onClick={() => setOpen(true)} title={format(translate("CS2M.UI.Moderation.Moderate"), {NAME: name})}>⋯</button>;
    }

    if (permissions) {
        return <PlayerPermissions id={id} name={name} onClose={close}/>;
    }

    return (
        <div className={styles.actions}>
            {confirmBan ? (
                <>
                    <span className={styles.confirm}>{format(translate("CS2M.UI.Moderation.ConfirmBan"), {NAME: name})}</span>
                    <button className={styles.danger} onClick={() => kick(true)}>{translate("CS2M.UI.Moderation.Ban")}</button>
                    <button className={styles.action} onClick={close}>{translate("CS2M.UI.Moderation.Cancel")}</button>
                </>
            ) : (
                <>
                    <button className={styles.action} onClick={() => setPermissions(true)}>{translate("CS2M.UI.Permissions.Button")}</button>
                    <button className={styles.action} onClick={() => kick(false)}>{translate("CS2M.UI.Moderation.Kick")}</button>
                    <button className={styles.danger} onClick={() => setConfirmBan(true)}>{translate("CS2M.UI.Moderation.Ban")}</button>
                    <button className={styles.action} onClick={close}>✕</button>
                </>
            )}
        </div>
    );
}

// Host only: lets everyone banned from this PC's sessions join again. The addresses are never shown, so it's all or none.
export const BannedPlayers = () => {
    const {translate} = useLocalization();
    const count = useValue(banCountBinding);
    if (count <= 0) {
        return null;
    }

    return (
        <div className={styles.bans}>
            <span className={styles.confirm}>{format(translate("CS2M.UI.Moderation.Banned"), {N: count})}</span>
            <button className={styles.action} onClick={() => trigger(mod.id, "ClearBans")}>{translate("CS2M.UI.Moderation.Unban")}</button>
        </div>
    );
}

// Why this player left the session (kicked, banned, or the city failed to load), or that they are hosting without
// a backup of the city, until dismissed. The notice is a translation key or plain text. In a session it sits in the
// HUD, or below the button of the hidden HUD.
export const DisconnectNotice = ({place}: { place?: "hud" | "below" }) => {
    const {translate} = useLocalization();
    const notice = useValue(noticeBinding);
    if (!notice) {
        return null;
    }

    const text = translate(notice, notice);
    const ok = <button className={styles.action} onClick={() => trigger(mod.id, "DismissDisconnectNotice")}>{translate("CS2M.UI.Moderation.OK")}</button>;
    if (place === "hud") {
        return (
            <div className={styles.drift}>
                <div className={styles.noticeText}>{text}</div>
                <div className={styles.driftButtons}>{ok}</div>
            </div>
        );
    }

    return (
        <div className={place === "below" ? `${styles.noticeBox} ${styles.noticeBelow}` : styles.noticeBox}>
            <span>{text}</span>
            {ok}
        </div>
    );
}
