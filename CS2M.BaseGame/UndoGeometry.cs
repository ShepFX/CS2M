using System;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     A rectangle on the ground: a building's lot.
    /// </summary>
    public struct UndoLot
    {
        public float X, Z;

        /// <summary>The direction its width runs in, of length 1.</summary>
        public float DirX, DirZ;

        public float HalfWidth, HalfDepth;

        /// <summary>The same lot, smaller by this much on each side, so lots that only touch don't overlap.</summary>
        public UndoLot Shrunk(float by)
        {
            UndoLot lot = this;
            lot.HalfWidth = Math.Max(0.1f, HalfWidth - by);
            lot.HalfDepth = Math.Max(0.1f, HalfDepth - by);
            return lot;
        }

        public bool Contains(float x, float z, float margin = 0f)
        {
            float dx = x - X, dz = z - Z;
            return Math.Abs(dx * DirX + dz * DirZ) <= HalfWidth + margin && Math.Abs(dz * DirX - dx * DirZ) <= HalfDepth + margin;
        }

        public bool Overlaps(UndoLot other) => !Separated(this, other) && !Separated(other, this);

        // whether the other lot lies entirely beyond one of this lot's sides
        private static bool Separated(UndoLot a, UndoLot b)
        {
            float dx = b.X - a.X, dz = b.Z - a.Z;
            float cos = Math.Abs(a.DirX * b.DirX + a.DirZ * b.DirZ), sin = Math.Abs(a.DirX * b.DirZ - a.DirZ * b.DirX);
            return Math.Abs(dx * a.DirX + dz * a.DirZ) >= a.HalfWidth + b.HalfWidth * cos + b.HalfDepth * sin ||
                   Math.Abs(dz * a.DirX - dx * a.DirZ) >= a.HalfDepth + b.HalfWidth * sin + b.HalfDepth * cos;
        }
    }

    /// <summary>
    ///     Outlines of areas on the ground, as x, z per corner.
    /// </summary>
    public static class UndoOutline
    {
        /// <summary>
        ///     Whether two outlines share ground. Ones that only share a border don't.
        /// </summary>
        public static bool Overlap(float[] a, float[] b)
        {
            return Inside(a, b) || Inside(b, a) || Cross(a, b);
        }

        // whether a corner, or a spot just inside the middle of a side, of the first lies in the second
        private static bool Inside(float[] a, float[] b)
        {
            int count = a.Length / 2;
            float turn = Area(a) >= 0f ? 1f : -1f;
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                float dx = a[next * 2] - a[i * 2], dz = a[next * 2 + 1] - a[i * 2 + 1];
                float length = (float)Math.Sqrt(dx * dx + dz * dz);
                if (length < 0.01f)
                {
                    continue;
                }

                const float inwards = 1f;
                float x = (a[i * 2] + a[next * 2]) / 2f - dz / length * inwards * turn;
                float z = (a[i * 2 + 1] + a[next * 2 + 1]) / 2f + dx / length * inwards * turn;
                if (Contains(a, x, z) && Contains(b, x, z))
                {
                    return true;
                }
            }

            return false;
        }

        private static float Area(float[] outline)
        {
            float area = 0f;
            int count = outline.Length / 2;
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                area += outline[i * 2] * outline[next * 2 + 1] - outline[next * 2] * outline[i * 2 + 1];
            }

            return area;
        }

        public static bool Contains(float[] outline, float x, float z)
        {
            bool inside = false;
            int count = outline.Length / 2;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                float zi = outline[i * 2 + 1], zj = outline[j * 2 + 1];
                if (zi > z != zj > z && x < (outline[j * 2] - outline[i * 2]) * (z - zi) / (zj - zi) + outline[i * 2])
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        // whether two sides cross each other at more than their ends
        private static bool Cross(float[] a, float[] b)
        {
            int countA = a.Length / 2, countB = b.Length / 2;
            for (int i = 0; i < countA; i++)
            {
                int nextA = (i + 1) % countA;
                for (int j = 0; j < countB; j++)
                {
                    int nextB = (j + 1) % countB;
                    if (Side(a, i, nextA, b, j) * Side(a, i, nextA, b, nextB) < 0f &&
                        Side(b, j, nextB, a, i) * Side(b, j, nextB, a, nextA) < 0f)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // 1 or -1 for the side of the line the corner is on, 0 when it is on it (within half a metre)
        private static float Side(float[] line, int from, int to, float[] corners, int corner)
        {
            float dx = line[to * 2] - line[from * 2], dz = line[to * 2 + 1] - line[from * 2 + 1];
            float length = (float)Math.Sqrt(dx * dx + dz * dz);
            if (length < 0.01f)
            {
                return 0f;
            }

            float distance = (dx * (corners[corner * 2 + 1] - line[from * 2 + 1]) - dz * (corners[corner * 2] - line[from * 2])) / length;
            return Math.Abs(distance) < 0.5f ? 0f : Math.Sign(distance);
        }
    }

    /// <summary>
    ///     How old a tree looks, as the number the game makes a new tree's growth from.
    /// </summary>
    public static class UndoTree
    {
        /// <summary>
        ///     The reverse of ObjectUtils.InitializeTreeState. State: 0 child, 1 teen, 2 adult, 4 elderly, 8 and more dead.
        /// </summary>
        public static float Age(int state, int growth)
        {
            float part = (growth + 0.5f) / 256f;
            if (state >= 8)
            {
                return 0.95f + part * 0.05f;
            }

            if (state >= 4)
            {
                return 0.6f + part * 0.35f;
            }

            if (state >= 2)
            {
                return 0.25f + part * 0.35f;
            }

            return state == 1 ? 0.1f + part * 0.15f : part * 0.1f;
        }
    }
}
