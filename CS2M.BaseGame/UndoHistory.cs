using System;
using System.Collections.Generic;
using System.Linq;
using CS2M.BaseGame.Commands;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     What an action did, for the texts (CS2M.UI.Undo.Kind.*).
    /// </summary>
    public enum UndoKind
    {
        Road,
        RoadUpgrade,
        Placement,
        Bulldoze,
        Zoning,
        Area,

        // these can't be undone
        Move,
        Rebuild,
        Line,
        Terrain,
        Water
    }

    /// <summary>
    ///     Something as it was before and after an action.
    /// </summary>
    public class UndoChange<T>
    {
        public T Before;
        public T After;
    }

    /// <summary>
    ///     The cells of one zone block an action painted: the zones' prefab names, empty for unzoned.
    /// </summary>
    public class UndoZoneBlock
    {
        /// <summary>The block's geometry, without cells.</summary>
        public ZoneCellsCommand Block;

        public readonly Dictionary<int, UndoChange<string>> Cells = new Dictionary<int, UndoChange<string>>();
    }

    /// <summary>
    ///     One action of this player: what it created, removed and changed. Everything is described by name and
    ///     position, as in the commands, so it stays valid when the game gives something a new entity.
    /// </summary>
    public class UndoAction
    {
        public UndoKind Kind;

        /// <summary>It removed or changed something that can't be put back, so none of it is undone.</summary>
        public bool Impossible;

        /// <summary>Goes up with each press of a mouse button; what one drag does is one action.</summary>
        public int Stroke;

        public float Time;

        /// <summary>What the city paid for it.</summary>
        public long Cost;

        public readonly Dictionary<string, EdgeData> CreatedEdges = new Dictionary<string, EdgeData>();
        public readonly Dictionary<string, EdgeData> RemovedEdges = new Dictionary<string, EdgeData>();

        /// <summary>The upgrades and the zoning along the removed segments, by the same key.</summary>
        public readonly Dictionary<string, EdgeUpgradeData> RemovedUpgrades = new Dictionary<string, EdgeUpgradeData>();

        public readonly Dictionary<string, ZoneCellsCommand[]> RemovedZoning = new Dictionary<string, ZoneCellsCommand[]>();

        public readonly Dictionary<string, NetRef> CreatedObjects = new Dictionary<string, NetRef>();
        public readonly Dictionary<string, DefinitionData[]> RemovedObjects = new Dictionary<string, DefinitionData[]>();

        public readonly Dictionary<string, UndoChange<EdgeUpgradeData>> EdgeUpgrades = new Dictionary<string, UndoChange<EdgeUpgradeData>>();
        public readonly Dictionary<string, UndoChange<NodeUpgradeData>> NodeUpgrades = new Dictionary<string, UndoChange<NodeUpgradeData>>();

        public readonly Dictionary<string, AreaData> CreatedAreas = new Dictionary<string, AreaData>();
        public readonly Dictionary<string, AreaData> RemovedAreas = new Dictionary<string, AreaData>();

        /// <summary>By the key of the new outline.</summary>
        public readonly Dictionary<string, UndoChange<AreaData>> ReshapedAreas = new Dictionary<string, UndoChange<AreaData>>();

        public readonly Dictionary<string, UndoZoneBlock> Zones = new Dictionary<string, UndoZoneBlock>();

        /// <summary>
        ///     What belonged to each created thing soon after the action (buildings along a road, its zoning, a
        ///     building's upgrades...). Anything else there later was added by someone since.
        /// </summary>
        public readonly Dictionary<string, HashSet<string>> Around = new Dictionary<string, HashSet<string>>();

        /// <summary>What already overlapped each removed thing. Anything else there later is in the way.</summary>
        public readonly Dictionary<string, HashSet<string>> Overlapping = new Dictionary<string, HashSet<string>>();

        /// <summary>Whether <see cref="Around" /> has been filled in.</summary>
        public bool Settled;

        public int Size => CreatedEdges.Count + RemovedEdges.Count + CreatedObjects.Count + RemovedObjects.Count +
                           EdgeUpgrades.Count + NodeUpgrades.Count + CreatedAreas.Count + RemovedAreas.Count +
                           ReshapedAreas.Count + Zones.Count;

        /// <summary>
        ///     Adds what the same drag did next. What it made and removed again needs no undoing.
        /// </summary>
        public void Merge(UndoAction later)
        {
            Impossible |= later.Impossible;
            Cost += later.Cost;
            Time = later.Time;
            Settled = false;
            foreach (KeyValuePair<string, EdgeData> removed in later.RemovedEdges)
            {
                if (CreatedEdges.Remove(removed.Key))
                {
                    continue;
                }

                RemovedEdges[removed.Key] = removed.Value;
                Copy(later.RemovedUpgrades, RemovedUpgrades, removed.Key);
                Copy(later.RemovedZoning, RemovedZoning, removed.Key);
                Copy(later.Overlapping, Overlapping, removed.Key);
            }

            foreach (KeyValuePair<string, DefinitionData[]> removed in later.RemovedObjects)
            {
                if (!CreatedObjects.Remove(removed.Key))
                {
                    RemovedObjects[removed.Key] = removed.Value;
                    Copy(later.Overlapping, Overlapping, removed.Key);
                }
            }

            foreach (KeyValuePair<string, AreaData> removed in later.RemovedAreas)
            {
                if (ReshapedAreas.TryGetValue(removed.Key, out UndoChange<AreaData> reshaped))
                {
                    ReshapedAreas.Remove(removed.Key);
                    RemovedAreas[UndoKeys.Area(reshaped.Before)] = reshaped.Before;
                }
                else if (!CreatedAreas.Remove(removed.Key))
                {
                    RemovedAreas[removed.Key] = removed.Value;
                }
            }

            AddAll(later.CreatedEdges, CreatedEdges);
            AddAll(later.CreatedObjects, CreatedObjects);
            AddAll(later.CreatedAreas, CreatedAreas);
            foreach (KeyValuePair<string, UndoChange<AreaData>> next in later.ReshapedAreas)
            {
                string before = UndoKeys.Area(next.Value.Before);
                if (CreatedAreas.Remove(before))
                {
                    CreatedAreas[next.Key] = next.Value.After;
                }
                else if (ReshapedAreas.TryGetValue(before, out UndoChange<AreaData> first))
                {
                    ReshapedAreas.Remove(before);
                    ReshapedAreas[next.Key] = new UndoChange<AreaData> { Before = first.Before, After = next.Value.After };
                }
                else
                {
                    ReshapedAreas[next.Key] = next.Value;
                }
            }

            MergeChanges(later.EdgeUpgrades, EdgeUpgrades);
            MergeChanges(later.NodeUpgrades, NodeUpgrades);
            foreach (KeyValuePair<string, UndoZoneBlock> block in later.Zones)
            {
                if (!Zones.TryGetValue(block.Key, out UndoZoneBlock mine))
                {
                    Zones[block.Key] = block.Value;
                    continue;
                }

                MergeChanges(block.Value.Cells, mine.Cells);
            }
        }

        private static void MergeChanges<TKey, T>(Dictionary<TKey, UndoChange<T>> from, Dictionary<TKey, UndoChange<T>> to)
        {
            foreach (KeyValuePair<TKey, UndoChange<T>> next in from)
            {
                if (to.TryGetValue(next.Key, out UndoChange<T> first))
                {
                    first.After = next.Value.After;
                }
                else
                {
                    to[next.Key] = next.Value;
                }
            }
        }

        private static void Copy<T>(Dictionary<string, T> from, Dictionary<string, T> to, string key)
        {
            if (from.TryGetValue(key, out T value))
            {
                to[key] = value;
            }
        }

        private static void AddAll<T>(Dictionary<string, T> from, Dictionary<string, T> to)
        {
            foreach (KeyValuePair<string, T> pair in from)
            {
                to[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>
    ///     Names for things that are the same whenever the same thing is described, also after it was rebuilt.
    /// </summary>
    public static class UndoKeys
    {
        public static string Edge(string prefab, float[] curve) => $"{prefab}|{At(curve, 0)}|{At(curve, 9)}";

        public static string Edge(EdgeData edge) => Edge(edge.Prefab, edge.Curve);

        public static string Object(string prefab, float[] position) => $"{prefab}|{At(position, 0)}";

        public static string Area(AreaData area) =>
            area.Prefab + "|" + string.Join(";", Enumerable.Range(0, area.Nodes.Length / 4).Select(i => Round(area.Nodes[i * 4]) + "," + Round(area.Nodes[i * 4 + 2])));

        public static string Block(ZoneCellsCommand block) =>
            $"{Round(block.PosX)},{Round(block.PosY)},{Round(block.PosZ)}|{Round(block.DirX)},{Round(block.DirY)}|{block.SizeX}x{block.SizeY}";

        /// <summary>What a player can change on a segment without replacing it.</summary>
        public static string State(EdgeUpgradeData edge) =>
            $"{edge.Prefab}|{edge.HasUpgrades}|{edge.General}|{edge.Left}|{edge.Right}|{At(edge.StartNode, 0)}|" +
            string.Join(";", (edge.SubReplacements ?? new SubReplacementData[0]).Select(s => $"{s.Prefab}:{s.Type}:{s.Side}:{s.AgeMask}"));

        public static string State(NodeUpgradeData node) =>
            $"{node.Prefab}|{node.HasUpgrades}|{node.General}|{node.Left}|{node.Right}";

        private static string At(float[] values, int from) =>
            values == null ? "" : $"{Round(values[from])},{Round(values[from + 1])},{Round(values[from + 2])}";

        private static long Round(float value) => (long)Math.Round(value * 10.0);
    }

    /// <summary>
    ///     This player's last actions, newest last.
    /// </summary>
    public class UndoHistory
    {
        public const int MaxActions = 20;

        /// <summary>An action that touched more than this can't be undone in one go.</summary>
        public const int MaxSize = 500;

        // only a pause in one drag; a press that went unnoticed must not make two actions one
        private const float MaxPause = 2f;

        private readonly List<UndoAction> _actions = new List<UndoAction>();

        public UndoAction Last => _actions.Count > 0 ? _actions[_actions.Count - 1] : null;

        public int Count => _actions.Count;

        public void Add(UndoAction action)
        {
            UndoAction last = Last;
            if (last != null && last.Stroke == action.Stroke && action.Time - last.Time <= MaxPause &&
                (last.Kind == action.Kind || action.Size == 0 && !action.Impossible))
            {
                last.Merge(action);
            }
            else if (action.Size == 0 && !action.Impossible)
            {
                return;
            }
            else if (last != null && last.Impossible && last.Size == 0 && action.Impossible && action.Size == 0 && last.Kind == action.Kind)
            {
                // one brush stroke after the other: saying once that it can't be undone is enough
                last.Time = action.Time;
                return;
            }
            else
            {
                _actions.Add(action);
                if (_actions.Count > MaxActions)
                {
                    _actions.RemoveAt(0);
                }
            }

            Last.Impossible |= Last.Size > MaxSize;
        }

        public void DropLast()
        {
            if (_actions.Count > 0)
            {
                _actions.RemoveAt(_actions.Count - 1);
            }
        }

        public void Clear() => _actions.Clear();
    }
}
