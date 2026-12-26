using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Street names: each game draws a random name for a new street, so the host sends its own whenever a
    ///     street is new or changes length (streets merge and split, and which of the names is kept can differ).
    ///     All streets are also repeated in turn, which covers joiners whose game drew names again while loading.
    ///     A street is found by one of its road segments. Custom names (renames) go through NameSyncSystem.
    /// </summary>
    public partial class StreetNameSyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<StreetNamesCommand> Pending = new InboundQueue<StreetNamesCommand>("StreetNameSyncSystem", 256, 4);

        private const float CheckInterval = 2f;
        private const int StreetsPerCommand = 256;

        // host: unchanged streets sent again with every check, in turn, so a name that went missing comes right
        private const int StreetsRepeated = 64;

        // joiner: the road itself can still be on its way
        private const float WaitForRoad = 10f;

        private struct Known
        {
            public Entity Segment;
            public int Length;
            public int Names;
        }

        private EntityQuery _streets;
        private Dictionary<Entity, Known> _known;
        private readonly List<KeyValuePair<float, StreetName>> _waiting = new List<KeyValuePair<float, StreetName>>();
        private float _lastCheck;
        private int _nextRepeat;

        protected override void OnCreate()
        {
            base.OnCreate();
            _streets = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Aggregate>(), ComponentType.ReadOnly<AggregateElement>(),
                    ComponentType.ReadOnly<RandomLocalizationIndex>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
        }

        protected override void OnUpdate()
        {
            switch (Command.CurrentRole)
            {
                case MultiplayerRole.Server:
                    Pending.Clear();
                    UpdateHost();
                    break;
                case MultiplayerRole.Client:
                    UpdateJoiner();
                    break;
                default:
                    _known = null;
                    _waiting.Clear();
                    _nextRepeat = 0;
                    break;
            }
        }

        // ---------- host ----------

        private void UpdateHost()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _lastCheck < CheckInterval)
            {
                return;
            }

            _lastCheck = now;
            var current = new Dictionary<Entity, Known>();
            var changed = new List<StreetName>();
            int repeated = 0;
            using (NativeArray<Entity> entities = _streets.ToEntityArray(Allocator.Temp))
            {
                if (_nextRepeat >= entities.Length)
                {
                    _nextRepeat = 0;
                }

                int repeatEnd = _nextRepeat + StreetsRepeated;
                for (int e = 0; e < entities.Length; e++)
                {
                    Entity entity = entities[e];
                    DynamicBuffer<AggregateElement> segments = EntityManager.GetBuffer<AggregateElement>(entity, true);
                    DynamicBuffer<RandomLocalizationIndex> indices = EntityManager.GetBuffer<RandomLocalizationIndex>(entity, true);
                    if (segments.Length == 0 || indices.Length == 0)
                    {
                        continue;
                    }

                    int hash = 17;
                    for (int i = 0; i < indices.Length; i++)
                    {
                        hash = unchecked(hash * 31 + indices[i].m_Index);
                    }

                    var street = new Known { Segment = segments[0].m_Edge, Length = segments.Length, Names = hash };
                    current[entity] = street;
                    // the streets there when hosting starts reach the joiners with the city
                    bool same = _known == null || (_known.TryGetValue(entity, out Known old) && old.Segment == street.Segment &&
                                                   old.Length == street.Length && old.Names == street.Names);
                    if (same && (e < _nextRepeat || e >= repeatEnd))
                    {
                        continue;
                    }

                    NetRef segment = NetRefs.Describe(EntityManager, street.Segment);
                    if (segment.Kind == 2)
                    {
                        var names = new int[indices.Length];
                        for (int i = 0; i < names.Length; i++)
                        {
                            names[i] = indices[i].m_Index;
                        }

                        changed.Add(new StreetName { Segment = segment, Indices = names });
                        repeated += same ? 1 : 0;
                    }
                }

                _nextRepeat = repeatEnd;
            }

            _known = current;
            for (int i = 0; i < changed.Count; i += StreetsPerCommand)
            {
                Command.SendToAll?.Invoke(new StreetNamesCommand
                {
                    Streets = changed.GetRange(i, System.Math.Min(StreetsPerCommand, changed.Count - i)).ToArray()
                });
            }

            if (changed.Count > repeated)
            {
                BaseGameLog.Info($"Street names sent: {changed.Count - repeated}");
            }
        }

        // ---------- joiner ----------

        private void UpdateJoiner()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            while (Pending.TryDequeue(out StreetNamesCommand command))
            {
                foreach (StreetName street in command.Streets)
                {
                    _waiting.Add(new KeyValuePair<float, StreetName>(now + WaitForRoad, street));
                }
            }

            // in the order they came, so the newest name of a street wins
            _waiting.RemoveAll(waiting =>
            {
                try
                {
                    if (Apply(waiting.Value))
                    {
                        return true;
                    }
                }
                catch (System.Exception e)
                {
                    Inbound.Failed(nameof(StreetNameSyncSystem), e);
                    return true;
                }

                if (now < waiting.Key)
                {
                    return false;
                }

                Inbound.Warn("street-missing", "Street name received for a road that isn't here");
                return true;
            });
        }

        /// <summary>
        ///     False when the road isn't here (yet).
        /// </summary>
        private bool Apply(StreetName street)
        {
            if (!NetRefs.Resolve(EntityManager, street.Segment, out Entity segment) || segment == Entity.Null ||
                !EntityManager.HasComponent<Aggregated>(segment))
            {
                return false;
            }

            Entity aggregate = EntityManager.GetComponentData<Aggregated>(segment).m_Aggregate;
            if (aggregate == Entity.Null || !EntityManager.HasBuffer<RandomLocalizationIndex>(aggregate))
            {
                return false;
            }

            DynamicBuffer<RandomLocalizationIndex> indices = EntityManager.GetBuffer<RandomLocalizationIndex>(aggregate);
            if (indices.Length != street.Indices.Length)
            {
                // not drawn yet for a street this new
                return false;
            }

            // how many names there are depends on the game's language: one this game doesn't have can't be shown
            Entity prefab = EntityManager.HasComponent<PrefabRef>(aggregate)
                ? EntityManager.GetComponentData<PrefabRef>(aggregate).m_Prefab
                : Entity.Null;
            if (prefab != Entity.Null && EntityManager.HasBuffer<LocalizationCount>(prefab))
            {
                DynamicBuffer<LocalizationCount> counts = EntityManager.GetBuffer<LocalizationCount>(prefab, true);
                for (int i = 0; i < counts.Length && i < street.Indices.Length; i++)
                {
                    if (street.Indices[i] >= counts[i].m_Count)
                    {
                        return true;
                    }
                }
            }

            bool changed = false;
            for (int i = 0; i < indices.Length; i++)
            {
                if (indices[i].m_Index != street.Indices[i])
                {
                    indices[i] = new RandomLocalizationIndex(street.Indices[i]);
                    changed = true;
                }
            }

            // the label on the road is only redrawn for updated streets
            if (changed && !EntityManager.HasComponent<BatchesUpdated>(aggregate))
            {
                EntityManager.AddComponent<BatchesUpdated>(aggregate);
            }

            return true;
        }
    }
}
