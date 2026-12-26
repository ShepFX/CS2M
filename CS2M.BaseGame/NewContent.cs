using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     The prefabs a command would add to the city. Commands are read before they are validated, so anything
    ///     in them can be null.
    /// </summary>
    public static class NewContent
    {
        public static HashSet<string> PrefabNames(CommandBase command)
        {
            var names = new HashSet<string>();
            switch (command)
            {
                case PlaceCommand place:
                    foreach (DefinitionData data in place.Definitions ?? new DefinitionData[0])
                    {
                        Add(names, data?.Prefab);
                        Add(names, data?.SubPrefab);
                        Add(names, data?.AttachedPrefab);
                        Add(names, data?.OwnerPrefab);
                        Add(names, data?.Course?.Prefab);
                    }

                    break;
                case RoadCommand road:
                    foreach (NetCourseData course in road.Courses ?? new NetCourseData[0])
                    {
                        Add(names, course?.Prefab);
                    }

                    break;
                case NetDiffCommand diff:
                    foreach (EdgeData edge in diff.CreatedEdges ?? new EdgeData[0])
                    {
                        Add(names, edge?.Prefab);
                    }

                    break;
                case RoadUpgradeCommand upgrade:
                    foreach (EdgeUpgradeData edge in upgrade.Edges ?? new EdgeUpgradeData[0])
                    {
                        Add(names, edge?.Prefab);
                        foreach (SubReplacementData sub in edge?.SubReplacements ?? new SubReplacementData[0])
                        {
                            Add(names, sub?.Prefab);
                        }
                    }

                    foreach (NodeUpgradeData node in upgrade.Nodes ?? new NodeUpgradeData[0])
                    {
                        Add(names, node?.Prefab);
                    }

                    break;
                case AreaChangeCommand areas:
                    foreach (AreaData area in areas.Created ?? new AreaData[0])
                    {
                        Add(names, area?.Prefab);
                    }

                    foreach (AreaUpdate update in areas.Updated ?? new AreaUpdate[0])
                    {
                        Add(names, update?.New?.Prefab);
                    }

                    break;
                case ZoneCellsCommand zoning:
                    foreach (string zone in zoning.ZoneNames ?? new string[0])
                    {
                        Add(names, zone);
                    }

                    break;
                case TransitLineCommand line:
                    Add(names, line.Prefab);
                    break;
            }

            return names;
        }

        private static void Add(HashSet<string> names, string name)
        {
            if (!string.IsNullOrEmpty(name))
            {
                names.Add(name);
            }
        }
    }
}
