import {bindValue, trigger, useValue} from "cs2/api";
import {useLocalization} from "cs2/l10n";
import mod from "../../mod.json";
import styles from "./pings.module.scss";
import {format} from "../util/format";

interface Ping {
    id: number;
    n: string;   // name
    c: string;   // colour
    x: number;   // % of screen width
    y: number;   // % of screen height
    o: number;   // opacity
    e?: number;  // out of view: direction to it, in degrees clockwise from the right
}

const pingsBinding = bindValue<string>(mod.id, 'Pings', '[]');

// The square corner of the drop points down and to the left, at 135 degrees
const drop = (ping: Ping, angle: number) => (
    <div className={styles.drop} style={{backgroundColor: ping.c, transform: `rotate(${angle - 135}deg)`}}>
        <div className={styles.eye}/>
    </div>
);

// Map pings: a pin with the player's name at the spot (the rings on the ground are drawn in-world by
// PingOverlaySystem), or a hint at the edge of the screen when it's out of view. Clicking the hint goes there.
export const Pings = () => {
    const {translate} = useLocalization();
    const json = useValue(pingsBinding);
    let pings: Ping[] = [];
    try {
        pings = JSON.parse(json);
    } catch {
        pings = [];
    }

    if (pings.length === 0) {
        return null;
    }

    return (
        <>
            <div className={styles.pins}>
                {pings.filter(ping => ping.e === undefined).map(ping => (
                    <div key={ping.id} className={styles.pin} style={{left: ping.x + "%", top: ping.y + "%", opacity: ping.o}}>
                        <span className={styles.name} style={{color: ping.c, borderColor: ping.c}}>{ping.n}</span>
                        {drop(ping, 90)}
                    </div>
                ))}
            </div>
            <div className={styles.hints}>
                {pings.filter(ping => ping.e !== undefined).map(ping => (
                    <button key={ping.id} className={styles.hint} style={{left: ping.x + "%", top: ping.y + "%", opacity: ping.o}}
                            title={format(translate("CS2M.UI.Ping.GoTo"), {NAME: ping.n})}
                            onClick={() => trigger(mod.id, "GoToPing", ping.id)}>
                        {drop(ping, ping.e ?? 0)}
                        <span className={styles.name} style={{color: ping.c, borderColor: ping.c}}>{ping.n}</span>
                    </button>
                ))}
            </div>
        </>
    );
}
