namespace CS2M.Networking
{
    /// <summary>
    ///     Joiner: remembers the session this game is in and says when to try joining it again after the
    ///     connection was lost. Times are seconds on any steady clock. Main thread only.
    /// </summary>
    public class ReconnectPlan
    {
        // Seconds to wait before each attempt. The host only notices a lost connection after a few seconds,
        // and until then the player's name and slot are still taken.
        private static readonly double[] Delays = { 3, 5, 10, 20, 30 };

        // Every reconnect costs the host a full save. The attempts only start over once the connection has held
        // this long, so one that keeps dropping can't go on forever.
        private const double StableSeconds = 60;

        private double? _nextAttempt;
        private double? _playingSince;

        public static int MaxAttempts => Delays.Length;

        /// <summary>
        ///     The session to go back to; null when there is none.
        /// </summary>
        public ConnectionConfig Session { get; private set; }

        /// <summary>
        ///     The current (or next) attempt, from 1; 0 when the connection wasn't lost.
        /// </summary>
        public int Attempt { get; private set; }

        /// <summary>
        ///     An attempt is planned but hasn't started.
        /// </summary>
        public bool Waiting => _nextAttempt != null;

        /// <summary>
        ///     The host let us in and its city is loading: from here on a lost connection is worth restoring.
        /// </summary>
        public void Joined(ConnectionConfig session)
        {
            Session = session;
        }

        public void Playing(double now)
        {
            // A resync also ends in playing; that's still the same connection
            _playingSince ??= now;
        }

        /// <summary>
        ///     The connection was lost, or an attempt failed. Plans the next attempt; false when there is no
        ///     session to go back to or no attempt left.
        /// </summary>
        public bool PlanNext(double now)
        {
            if (Session == null)
            {
                return false;
            }

            if (_playingSince != null && now - _playingSince >= StableSeconds)
            {
                Attempt = 0;
            }

            _playingSince = null;
            if (Attempt >= Delays.Length)
            {
                return false;
            }

            _nextAttempt = now + Delays[Attempt];
            Attempt++;
            return true;
        }

        /// <summary>
        ///     Whether the planned attempt is due. True once per attempt.
        /// </summary>
        public bool TakeDue(double now)
        {
            if (_nextAttempt == null || now < _nextAttempt)
            {
                return false;
            }

            _nextAttempt = null;
            return true;
        }

        /// <summary>
        ///     The player left the session, or it's no use trying again.
        /// </summary>
        public void Forget()
        {
            Session = null;
            Attempt = 0;
            _nextAttempt = null;
            _playingSince = null;
        }
    }
}
