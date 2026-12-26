using CS2M.API.Commands;
using Game;
using Game.Tools;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Joiners: puts a tool the host doesn't allow away before it gets to do anything, however it was picked.
    ///     Runs in the PreTool phase, ahead of the tools' own update.
    /// </summary>
    public partial class ToolGuardSystem : GameSystemBase
    {
        private ToolSystem _toolSystem;
        private DefaultToolSystem _defaultTool;

        protected override void OnCreate()
        {
            base.OnCreate();
            _toolSystem = World.GetOrCreateSystemManaged<ToolSystem>();
            _defaultTool = World.GetOrCreateSystemManaged<DefaultToolSystem>();
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole == MultiplayerRole.Client && Permissions.Block(Needed(_toolSystem.activeTool)))
            {
                _toolSystem.activeTool = _defaultTool;
            }
        }

        private static Permission Needed(ToolBaseSystem tool)
        {
            switch (tool)
            {
                case BulldozeToolSystem _:
                    return Permission.Bulldoze;
                case TerrainToolSystem _:
                case WaterToolSystem _:
                    return Permission.Terrain;
                case NetToolSystem _:
                case ObjectToolSystem _:
                case ZoneToolSystem _:
                case AreaToolSystem _:
                case RouteToolSystem _:
                case UpgradeToolSystem _:
                    return Permission.Build;
                default:
                    // looking around, selecting, map tiles (MapTileSyncSystem)
                    return Permission.None;
            }
        }
    }
}
