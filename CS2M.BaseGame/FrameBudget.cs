using System.Diagnostics;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     How long a check of the whole city may take in one frame. What doesn't fit goes on in the next frame, so
    ///     a big city makes the check take longer instead of making the game stutter.
    /// </summary>
    public readonly struct FrameBudget
    {
        /// <summary>For a check that runs in the background, in milliseconds.</summary>
        public const double Background = 0.5;

        private readonly long _end;

        private FrameBudget(long end)
        {
            _end = end;
        }

        public static FrameBudget Start(double milliseconds = Background) =>
            new FrameBudget(Stopwatch.GetTimestamp() + (long)(milliseconds * Stopwatch.Frequency / 1000));

        /// <summary>Whether the rest has to wait for the next frame.</summary>
        public bool Spent => Stopwatch.GetTimestamp() >= _end;
    }
}
