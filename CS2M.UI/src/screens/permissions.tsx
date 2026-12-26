import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import {useState} from "react";
import mod from "../../mod.json";
import {format} from "../util/format";
import hud from "./hud.module.scss";
import styles from "./permissions.module.scss";

// {"0": what new joiners may do, "<player id>": what that player may do}, {} unless hosting
const permissionsBinding = bindValue<string>(mod.id, 'Permissions', '{}');
const blockedBinding = bindValue<string>(mod.id, 'PermissionBlocked', '');

const NEW_JOINERS = 0;

// The values of the mod's Permission enum
const PERMISSIONS: Array<[string, number]> = [
    ["Build", 1], ["Bulldoze", 2], ["Terrain", 4], ["Money", 8], ["Manage", 16], ["Speed", 32],
];

const useAllowed = (id: number): number | undefined => {
    const json = useValue(permissionsBinding);
    try {
        return JSON.parse(json)[id];
    } catch {
        return undefined;
    }
};

const Toggles = ({id, allowed}: {id: number, allowed: number}) => {
    const {translate} = useLocalization();
    return (
        <div className={styles.toggles}>
            {PERMISSIONS.map(([name, value]) => {
                const on = (allowed & value) !== 0;
                return (
                    <button key={name} className={on ? styles.on : styles.off} title={translate(`CS2M.UI.Permissions.${name}.Hint`) ?? ""}
                            onClick={() => trigger(mod.id, "SetPermission", id, value, !on)}>
                        <span className={styles.mark}>{on ? "✓" : "✕"}</span>
                        <span>{translate(`CS2M.UI.Permissions.${name}`)}</span>
                    </button>
                );
            })}
        </div>
    );
};

// Host only: what one player may do, in place of the other actions on their row
export const PlayerPermissions = ({id, name, onClose}: {id: number, name: string, onClose: () => void}) => {
    const {translate} = useLocalization();
    const allowed = useAllowed(id);
    if (allowed === undefined) {
        return null;
    }

    return (
        <div className={styles.box}>
            <div className={styles.header}>
                <span className={styles.title}>{format(translate("CS2M.UI.Permissions.Player"), {NAME: name})}</span>
                <button className={hud.action} onClick={onClose}>{translate("CS2M.UI.Permissions.Done")}</button>
            </div>
            <Toggles id={id} allowed={allowed}/>
        </div>
    );
};

// Host only: the same for players who join for the first time
export const NewJoinerPermissions = () => {
    const {translate} = useLocalization();
    const allowed = useAllowed(NEW_JOINERS);
    const [open, setOpen] = useState(false);
    if (allowed === undefined) {
        return null;
    }

    const count = PERMISSIONS.filter(([, value]) => (allowed & value) !== 0).length;
    return (
        <div className={styles.joiners}>
            <div className={styles.header}>
                <span className={styles.title}>{translate("CS2M.UI.Permissions.NewJoiners")}</span>
                <button className={hud.action} onClick={() => setOpen(!open)}>
                    {open ? translate("CS2M.UI.Permissions.Done") : `${count}/${PERMISSIONS.length}`}
                </button>
            </div>
            {open && <Toggles id={NEW_JOINERS} allowed={allowed}/>}
        </div>
    );
};

// Joiners: what the host just stopped, for a few seconds, also when the HUD is collapsed
export const PermissionNotice = () => {
    const {translate} = useLocalization();
    const blocked = useValue(blockedBinding);
    if (!blocked) {
        return null;
    }

    return (
        <div className={styles.noticeLayer}>
            <div className={styles.notice}>{translate(`CS2M.UI.Permissions.Blocked.${blocked}`)}</div>
        </div>
    );
};
