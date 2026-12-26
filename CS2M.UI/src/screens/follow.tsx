import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import mod from "../../mod.json";
import styles from "./hud.module.scss";
import {format} from "../util/format";
import {Player, playersBinding} from "./hud";

const followingBinding = bindValue<number>(mod.id, 'Following', -1);

// On a player's row in the HUD: moves this camera with theirs, or stops doing so
export const FollowButton = ({id, name}: {id: number, name: string}) => {
    const {translate} = useLocalization();
    if (useValue(followingBinding) === id) {
        return <button className={styles.following} onClick={() => trigger(mod.id, "StopFollowing")}>{translate("CS2M.UI.Follow.Stop")}</button>;
    }

    return (
        <button className={styles.action} title={format(translate("CS2M.UI.Follow.Hint"), {NAME: name})}
                onClick={() => trigger(mod.id, "FollowPlayer", id)}>{translate("CS2M.UI.Follow.Start")}</button>
    );
}

// Top centre while following someone, also when the HUD is collapsed
export const FollowBanner = () => {
    const {translate} = useLocalization();
    const following = useValue(followingBinding);
    const json = useValue(playersBinding);
    if (following < 0) {
        return null;
    }

    let player: Player | undefined;
    try {
        player = (JSON.parse(json) as Player[]).find(p => p.id === following);
    } catch {
        player = undefined;
    }

    if (!player) {
        return null;
    }

    return (
        <div className={styles.followLayer}>
            <div className={styles.followBanner} style={{borderColor: player.c}}>
                <span className={styles.followName}>{format(translate("CS2M.UI.Follow.Banner"), {NAME: player.n})}</span>
                <span className={styles.activity}>{translate("CS2M.UI.Follow.BannerHint")}</span>
                <button className={styles.following} onClick={() => trigger(mod.id, "StopFollowing")}>{translate("CS2M.UI.Follow.Stop")}</button>
            </div>
        </div>
    );
}
