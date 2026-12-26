using System;
using System.Collections.Generic;

namespace CS2M.BaseGame
{
    /// <summary>
    ///     What is wrong with one building or tree, as far as the joiners need to know.
    /// </summary>
    public struct HazardState
    {
        public bool Burning;
        public bool Reported;
        public bool Destroyed;
        public float Fire;
        public float Cleared;
        public float WeatherDamage;
        public float FireDamage;
        public float WaterDamage;

        public bool SameKind(HazardState other) =>
            Burning == other.Burning && Reported == other.Reported && Destroyed == other.Destroyed &&
            // the last step of clearing a ruin may be small, but it is what removes it
            (Cleared >= 1f) == (other.Cleared >= 1f);

        public bool Near(HazardState other) =>
            Math.Abs(Fire - other.Fire) < 4f && Math.Abs(Cleared - other.Cleared) < 0.03f &&
            Math.Abs(WeatherDamage - other.WeatherDamage) < 0.03f && Math.Abs(FireDamage - other.FireDamage) < 0.03f &&
            Math.Abs(WaterDamage - other.WaterDamage) < 0.03f;
    }

    /// <summary>
    ///     Decides which burning, damaged and destroyed things the host sends next. A fire that starts or goes out
    ///     and a building that collapses go out at once. How strongly things burn changes all the time, so that is
    ///     limited: a forest fire can cover thousands of trees. Everything burning or in ruins is also repeated in
    ///     turn, which covers joiners who missed something.
    ///     No game types here, so it can be tested without the game.
    /// </summary>
    public sealed class HazardPlan<TKey>
    {
        /// <summary>Changes of strength, and repeats, sent at most in one step.</summary>
        public const int PerStep = 100;

        /// <summary>Repeats sent in a step even when there are many changes.</summary>
        public const int RepeatsPerStep = 25;

        /// <summary>Seconds from the end of one round of repeats to the next.</summary>
        public const float RoundInterval = 10f;

        private struct Sent
        {
            public HazardState State;
            public float Time;
        }

        private readonly Dictionary<TKey, Sent> _sent = new Dictionary<TKey, Sent>();
        private readonly Queue<TKey> _round = new Queue<TKey>();
        private bool _started;
        private bool _inRound;
        private float _lastRound = float.NegativeInfinity;

        /// <summary>To send now, with the current state.</summary>
        public List<TKey> Send { get; } = new List<TKey>();

        /// <summary>No longer burning, damaged or destroyed, or removed altogether.</summary>
        public List<TKey> Gone { get; } = new List<TKey>();

        /// <summary>A round of repeats starts with this step.</summary>
        public bool First { get; private set; }

        /// <summary>A round of repeats ends with this step.</summary>
        public bool Last { get; private set; }

        public void Reset()
        {
            _sent.Clear();
            _round.Clear();
            Send.Clear();
            Gone.Clear();
            _started = false;
            _inRound = false;
            _lastRound = float.NegativeInfinity;
        }

        public void Step(Dictionary<TKey, HazardState> current, float now)
        {
            Send.Clear();
            Gone.Clear();
            First = false;
            Last = false;

            foreach (TKey key in _sent.Keys)
            {
                if (!current.ContainsKey(key))
                {
                    Gone.Add(key);
                }
            }

            foreach (TKey key in Gone)
            {
                _sent.Remove(key);
            }

            var chosen = new HashSet<TKey>();
            var changed = new List<KeyValuePair<float, TKey>>();
            foreach (KeyValuePair<TKey, HazardState> thing in current)
            {
                if (!_started)
                {
                    // the damage there when hosting starts reaches the joiners with the city
                    _sent[thing.Key] = new Sent { State = thing.Value, Time = now };
                }
                else if (!_sent.TryGetValue(thing.Key, out Sent sent) || !sent.State.SameKind(thing.Value))
                {
                    chosen.Add(thing.Key);
                }
                else if (!sent.State.Near(thing.Value))
                {
                    changed.Add(new KeyValuePair<float, TKey>(sent.Time, thing.Key));
                }
            }

            _started = true;
            // the longest unsent first, so everything gets its turn
            changed.Sort((a, b) => a.Key.CompareTo(b.Key));
            int changes = Math.Min(changed.Count, PerStep - RepeatsPerStep);
            for (int i = 0; i < changes; i++)
            {
                chosen.Add(changed[i].Value);
            }

            Repeat(current, chosen, PerStep - changes, now);
            foreach (TKey key in chosen)
            {
                _sent[key] = new Sent { State = current[key], Time = now };
                Send.Add(key);
            }
        }

        private void Repeat(Dictionary<TKey, HazardState> current, HashSet<TKey> chosen, int count, float now)
        {
            if (!_inRound)
            {
                if (now - _lastRound < RoundInterval)
                {
                    return;
                }

                _inRound = true;
                First = true;
                foreach (KeyValuePair<TKey, HazardState> thing in current)
                {
                    if (thing.Value.Burning || thing.Value.Destroyed)
                    {
                        _round.Enqueue(thing.Key);
                    }
                }
            }

            while (count > 0 && _round.Count > 0)
            {
                TKey key = _round.Dequeue();
                if (current.ContainsKey(key))
                {
                    chosen.Add(key);
                    count--;
                }
            }

            if (_round.Count == 0)
            {
                _inRound = false;
                _lastRound = now;
                Last = true;
            }
        }
    }
}
