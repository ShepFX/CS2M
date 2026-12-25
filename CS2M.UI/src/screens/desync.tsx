import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import mod from "../../mod.json";
import {format} from "../util/format";
import styles from "./hud.module.scss";

// Joiners only: how many things differ from the host's city, by kind (FingerprintKind); [] while in sync
const driftBinding = bindValue<string>(mod.id, 'Drift', '[]');
const KINDS = ["Networks", "PlacedBuildings", "GrownBuildings", "Areas", "Lines"];

const useDrift = (): number[] => {
    const json = useValue(driftBinding);
    try {
        return JSON.parse(json);
    } catch {
        return [];
    }
};

// On the hidden HUD
export const DriftBadge = () => {
    const {translate} = useLocalization();
    return useDrift().length > 0
        ? <span className={styles.badge} title={translate("CS2M.UI.Desync.Title") ?? ""}>!</span>
        : null;
};

// In the HUD: what differs, with a resync or "later"
export const DriftNotice = () => {
    const {translate} = useLocalization();
    const drift = useDrift();
    if (drift.length === 0) {
        return null;
    }

    const parts = KINDS
        .map((kind, i) => drift[i] > 0 ? format(translate(`CS2M.UI.Desync.${kind}`), {N: drift[i]}) : "")
        .filter(part => part);
    return (
        <div className={styles.drift}>
            <div className={styles.driftTitle}>{translate("CS2M.UI.Desync.Title")}</div>
            <div className={styles.driftParts}>{parts.join(", ")}</div>
            <div className={styles.driftButtons}>
                <button className={styles.danger} title={translate("CS2M.UI.Resync.Hint") ?? ""} onClick={() => trigger(mod.id, "Resync")}>
                    {translate("CS2M.UI.Resync.Button")}
                </button>
                <button className={styles.action} onClick={() => trigger(mod.id, "DismissDrift")}>{translate("CS2M.UI.Desync.Later")}</button>
            </div>
        </div>
    );
};
