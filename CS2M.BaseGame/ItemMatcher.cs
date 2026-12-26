using System;
using System.Collections.Generic;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     One thing in a city, as two games can compare it: what it is and where.
    /// </summary>
    public struct CityItem
    {
        public string Name;
        public float X;
        public float Z;

        /// <summary>The distance between a road segment's ends, so two different ones with the same middle don't match.</summary>
        public float Size;

        /// <summary>For networks, which can run above each other; 0 for everything else.</summary>
        public float Height;
    }

    /// <summary>
    ///     Finds which things one city has and the other doesn't.
    ///     No game types here, so it can be tested without the game.
    /// </summary>
    public static class ItemMatcher
    {
        private const float MaxDistance = 0.5f;
        private const float MaxSizeDifference = 1f;

        // the ground can be a little higher or lower in another game; roads above each other are further apart
        private const float MaxHeightDifference = 4f;

        /// <summary>
        ///     Pairs up the items of two lists, each with at most one of the other, and returns the indices of those
        ///     left over.
        /// </summary>
        public static void Compare(IReadOnlyList<CityItem> first, IReadOnlyList<CityItem> second, out List<int> onlyFirst,
            out List<int> onlySecond)
        {
            var cells = new Dictionary<(string, int, int), List<int>>();
            for (int i = 0; i < second.Count; i++)
            {
                (string, int, int) cell = Cell(second[i], 0, 0);
                if (!cells.TryGetValue(cell, out List<int> items))
                {
                    cells[cell] = items = new List<int>(1);
                }

                items.Add(i);
            }

            onlyFirst = new List<int>();
            var used = new bool[second.Count];
            for (int i = 0; i < first.Count; i++)
            {
                int match = Nearest(first[i], second, cells, used);
                if (match < 0)
                {
                    onlyFirst.Add(i);
                }
                else
                {
                    used[match] = true;
                }
            }

            onlySecond = new List<int>();
            for (int i = 0; i < used.Length; i++)
            {
                if (!used[i])
                {
                    onlySecond.Add(i);
                }
            }
        }

        private static int Nearest(CityItem item, IReadOnlyList<CityItem> others, Dictionary<(string, int, int), List<int>> cells,
            bool[] used)
        {
            int nearest = -1;
            float best = MaxDistance * MaxDistance;
            // a cell is a metre wide, more than the distance allowed, so the ones next to it are enough
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!cells.TryGetValue(Cell(item, dx, dz), out List<int> near))
                    {
                        continue;
                    }

                    foreach (int i in near)
                    {
                        float x = others[i].X - item.X, z = others[i].Z - item.Z;
                        float distance = x * x + z * z;
                        if (!used[i] && distance <= best && Math.Abs(others[i].Size - item.Size) <= MaxSizeDifference &&
                            Math.Abs(others[i].Height - item.Height) <= MaxHeightDifference)
                        {
                            best = distance;
                            nearest = i;
                        }
                    }
                }
            }

            return nearest;
        }

        private static (string, int, int) Cell(CityItem item, int dx, int dz) =>
            (item.Name ?? "", (int)Math.Floor(item.X) + dx, (int)Math.Floor(item.Z) + dz);
    }
}
