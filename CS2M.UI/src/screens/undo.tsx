import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import mod from "../../mod.json";
import {format} from "../util/format";
import permissions from "./permissions.module.scss";
import styles from "./undo.module.scss";

// What an undo would undo (UndoKind), "Busy" for a moment after one, or empty
const nextBinding = bindValue<string>(mod.id, 'UndoNext', '');
// "<result>:<UndoKind>" for a few seconds after an undo
const noticeBinding = bindValue<string>(mod.id, 'UndoNotice', '');

// A row of its own under the HUD's header, once there is something to undo
export const UndoButton = () => {
    const {translate} = useLocalization();
    const next = useValue(nextBinding);
    if (next === "") {
        return null;
    }

    const ready = next !== "Busy";
    return (
        <button
            className={ready ? styles.button : styles.idle}
            title={translate("CS2M.UI.Undo.Hint") ?? ""}
            onClick={() => ready && trigger(mod.id, "Undo")}>
            {ready
                ? format(translate("CS2M.UI.Undo.Button"), {ACTION: translate(`CS2M.UI.Undo.Kind.${next}`) ?? ""})
                : translate("CS2M.UI.Undo.Busy")}
        </button>
    );
};

// What came of the last undo, also when the HUD is collapsed
export const UndoNotice = () => {
    const {translate} = useLocalization();
    const [result, kind] = useValue(noticeBinding).split(":");
    if (!result) {
        return null;
    }

    const good = result === "Done" || result === "Partly";
    return (
        <div className={permissions.noticeLayer}>
            <div className={good ? styles.done : permissions.notice}>
                {format(translate(`CS2M.UI.Undo.${result}`), {ACTION: translate(`CS2M.UI.Undo.Kind.${kind}`) ?? ""})}
            </div>
        </div>
    );
};
