using System;
using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     What the host can allow or forbid a joiner to do. The values are sent to joiners and saved in the host's
    ///     settings, and the names are part of the text keys (CS2M.UI.Permissions.*).
    /// </summary>
    [Flags]
    public enum Permission
    {
        None = 0,

        /// <summary>Roads and other networks, zoning, buildings, areas and transport lines.</summary>
        Build = 1,

        /// <summary>The bulldozer, and the delete buttons in the panels.</summary>
        Bulldoze = 2,

        /// <summary>Terraforming and water sources.</summary>
        Terrain = 4,

        /// <summary>Taxes, service budgets and loans.</summary>
        Money = 8,

        /// <summary>Policies, building settings, names, colours, map tiles and the development tree.</summary>
        Manage = 16,

        /// <summary>Pause and game speed.</summary>
        Speed = 32,

        All = Build | Bulldoze | Terrain | Money | Manage | Speed
    }

    /// <summary>
    ///     Joiner: what the host lets this player do. The sync systems, the tool guard and the panel patches ask here
    ///     before a change happens or before it is sent, so nothing is left behind only in this game. The host checks
    ///     every command again (<see cref="Needed" />), whatever the joiner's game does.
    /// </summary>
    public static class Permissions
    {
        public static readonly Permission[] Each =
        {
            Permission.Build, Permission.Bulldoze, Permission.Terrain, Permission.Money, Permission.Manage, Permission.Speed
        };

        /// <summary>
        ///     Everything, unless the host said otherwise. Set back when the session ends.
        /// </summary>
        public static Permission Allowed { get; set; } = Permission.All;

        /// <summary>
        ///     The last thing that was blocked, for the message on screen, and a number that goes up each time.
        /// </summary>
        public static Permission LastBlocked { get; private set; }

        public static int BlockedCount { get; private set; }

        /// <summary>
        ///     Whether this player may not do something that needs any one of these. Always false for the host and
        ///     outside a session.
        /// </summary>
        public static bool IsBlocked(Permission needed) =>
            Command.CurrentRole == MultiplayerRole.Client && !Allows(Allowed, needed);

        /// <summary>
        ///     The same as <see cref="IsBlocked" />, and tells the player when it is blocked.
        /// </summary>
        public static bool Block(Permission needed)
        {
            if (!IsBlocked(needed))
            {
                return false;
            }

            LastBlocked = needed;
            BlockedCount++;
            return true;
        }

        /// <summary>
        ///     One of the needed permissions is enough; needing nothing is always allowed.
        /// </summary>
        public static bool Allows(Permission allowed, Permission needed) =>
            needed == Permission.None || (allowed & needed) != 0;

        /// <summary>
        ///     The permissions of which a joiner needs one to send this command. None for what is always allowed
        ///     (chat, cursors, resync requests). Commands are read before they are validated, so anything in them can
        ///     be null.
        /// </summary>
        public static Permission Needed(CommandBase command)
        {
            switch (command)
            {
                case RoadCommand _:
                // building a road also removes what it replaces, so this is never the bulldozer
                case NetDiffCommand _:
                case RoadUpgradeCommand _:
                case PlaceCommand _:
                case RebuildCommand _:
                case ZoneCellsCommand _:
                case TransitLineCommand _:
                // whoever makes a line also sends its colour and number
                case TransitLineSettingsCommand _:
                    return Permission.Build;
                case BulldozeCommand _:
                    return Permission.Bulldoze;
                // the line tool removes lines too
                case TransitLineDeleteCommand _:
                    return Permission.Build | Permission.Bulldoze;
                case AreaChangeCommand areas:
                    // the bulldozer only removes areas; the area tool can remove one as well as change it
                    return areas.Created?.Length > 0 || areas.Updated?.Length > 0
                        ? Permission.Build
                        : Permission.Build | Permission.Bulldoze;
                case TerrainBrushCommand _:
                case WaterSourceCommand _:
                    return Permission.Terrain;
                // what a tool action cost
                case ChargeCommand _:
                    return Permission.Build | Permission.Bulldoze | Permission.Terrain;
                case TaxCommand _:
                case BudgetCommand _:
                case LoanRequestCommand _:
                    return Permission.Money;
                case PolicyCommand _:
                case BuildingPolicyCommand _:
                case RenameCommand _:
                case ColorCommand _:
                case DevTreeRequestCommand _:
                case TilePurchaseRequestCommand _:
                    return Permission.Manage;
                case SpeedCommand _:
                    return Permission.Speed;
                default:
                    return Permission.None;
            }
        }

        /// <summary>
        ///     The single permissions in a set, in a fixed order.
        /// </summary>
        public static IEnumerable<Permission> Split(Permission set)
        {
            foreach (Permission permission in Each)
            {
                if ((set & permission) != 0)
                {
                    yield return permission;
                }
            }
        }
    }
}
