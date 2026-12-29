import {getModule, ModRegistrar} from "cs2/modding";
import {MenuUIExtensions, PauseMenuCSMExtend} from "extends/main-menu";
import {JoinGameMenu} from "./screens/join-game-menu";
import {HostGameMenu} from "./screens/host-game-menu";
import {ChatPanel} from "./screens/chat";
import {CursorLabels} from "./screens/cursors";
import {PermissionNotice} from "./screens/permissions";
import {Pings} from "./screens/pings";
import {UndoNotice} from "./screens/undo";
import {JoinRequests} from "./screens/join-requests";
import {ReconnectStatus} from "./screens/reconnect";
import {MultiplayerHud} from "./screens/hud";
import {FollowBanner} from "./screens/follow";
import {DisconnectNotice} from "./screens/moderation";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.extend('game-ui/common/input/button/labeled-icon-button.tsx', 'LabeledIconButton', PauseMenuCSMExtend);
    moduleRegistry.add('cs2m/screens/join-game-menu.tsx', JoinGameMenu);
    moduleRegistry.add('cs2m/screens/host-game-menu.tsx', HostGameMenu);

    moduleRegistry.extend('game-ui/common/animations/transition-group-coordinator.tsx', 'TransitionGroupCoordinator', MenuUIExtensions);

    moduleRegistry.append('Game', CursorLabels);
    moduleRegistry.append('Game', Pings);
    moduleRegistry.append('Game', ReconnectStatus);
    moduleRegistry.append('Game', PermissionNotice);
    moduleRegistry.append('Game', UndoNotice);
    moduleRegistry.append('Game', JoinRequests);
    // The HUD shows the chat, so the old chat button (ChatIcon) is no longer added
    moduleRegistry.append('Game', MultiplayerHud);
    moduleRegistry.append('Game', FollowBanner);
    // A failed join ends in the main menu
    moduleRegistry.append('Menu', DisconnectNotice);
    getModule('game-ui/game/components/game-panel-renderer.tsx', 'gamePanelComponents')['CS2M.UI.ChatPanel'] = ChatPanel;
}

export default register;
