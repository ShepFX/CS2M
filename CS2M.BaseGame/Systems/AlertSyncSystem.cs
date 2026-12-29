using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Colossal.Serialization.Entities;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Notifications;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Warning icons (no water, no power, no access...) on buildings and networks. Each game works them out from
    ///     its own water, power and traffic simulation, which never run quite alike, so one player could see a
    ///     problem the others don't. The host sends its icons and the joiners show exactly those.
    ///     Only the icons are changed: the state underneath stays the joiner's own, and its game puts some icons
    ///     back by itself, so the joiner compares about once a second.
    ///     Both go through the icons in passes, a little every frame: a power cut can mean thousands of them.
    /// </summary>
    public partial class AlertSyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<AlertsCommand> Pending = new InboundQueue<AlertsCommand>("AlertSyncSystem", 1024, 64);

        private const float SendInterval = 2f;
        private const float CompleteInterval = 300f;
        private const float ShowInterval = 1f;
        private const int AlertsPerCommand = 500;

        // joiner: a power cut can put an icon on thousands of buildings at once
        private const int ChangesPerPass = 500;

        // an owner can show the same icon twice, the second time at its secondary location
        private readonly struct IconKey : IEquatable<IconKey>
        {
            public readonly Entity Owner;
            public readonly Entity Prefab;
            public readonly bool Secondary;

            public IconKey(Entity owner, Entity prefab, bool secondary)
            {
                Owner = owner;
                Prefab = prefab;
                Secondary = secondary;
            }

            public IconFlags Flags => Secondary ? IconFlags.SecondaryLocation : default;
            public bool Equals(IconKey other) => Owner == other.Owner && Prefab == other.Prefab && Secondary == other.Secondary;
            public override bool Equals(object other) => other is IconKey key && Equals(key);
            public override int GetHashCode() => unchecked((Owner.GetHashCode() * 31 + Prefab.GetHashCode()) * 2 + (Secondary ? 1 : 0));
        }

        private struct Shown
        {
            public Entity Target;
            public IconPriority Priority;
            public bool Elsewhere;
            public float3 Location;
        }

        // joiner: one of the host's icons, and what it belongs to here once that is found
        private sealed class Wanted
        {
            public AlertData Alert;
            public string IconName;
            public Entity Owner;
            public Entity IconPrefab;
        }

        private IconCommandSystem _iconCommands;
        private PrefabSystem _prefabSystem;
        private EntityQuery _owners;
        private EntityQuery _buildingConfiguration;
        private readonly Dictionary<Entity, bool> _shared = new Dictionary<Entity, bool>();

        // the pass that is under way, or null. It stops for this frame wherever it yields
        private IEnumerator<bool> _pass;
        private FrameBudget _budget;

        // host: what the joiners were told
        private Dictionary<IconKey, KeyValuePair<AlertData, string>> _sent;
        private float _lastSend;
        private float _lastComplete;

        // joiner: the host's icons, starting with those in the city it sent
        private Dictionary<string, Wanted> _wanted;
        private Dictionary<string, Wanted> _incoming;
        private float _lastShow;

        // joiner: the pass is going through the host's icons, so they can't change now
        private bool _comparing;

        protected override void OnCreate()
        {
            base.OnCreate();
            _iconCommands = World.GetOrCreateSystemManaged<IconCommandSystem>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _owners = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<IconElement>() },
                Any = new[]
                {
                    ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Game.Net.Node>(), ComponentType.ReadOnly<Game.Net.Edge>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _buildingConfiguration = GetEntityQuery(ComponentType.ReadOnly<BuildingConfigurationData>());
        }

        protected override void OnUpdate()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            switch (Command.CurrentRole)
            {
                case MultiplayerRole.Server:
                    Pending.Clear();
                    if (_pass == null && now - _lastSend >= SendInterval)
                    {
                        _lastSend = now;
                        _pass = Send(now);
                    }

                    Continue();
                    break;
                case MultiplayerRole.Client:
                    _wanted ??= FromCity();
                    while (!_comparing && Pending.TryDequeue(out AlertsCommand command))
                    {
                        Receive(command);
                    }

                    if (_pass == null && now - _lastShow >= ShowInterval)
                    {
                        _lastShow = now;
                        _pass = Show();
                    }

                    Continue();
                    break;
                default:
                    Stop();
                    _sent = null;
                    _wanted = null;
                    _incoming = null;
                    _lastComplete = 0f;
                    _shared.Clear();
                    break;
            }
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Stop();
        }

        protected override void OnDestroy()
        {
            Stop();
            base.OnDestroy();
        }

        // ---------- both sides ----------

        private void Continue()
        {
            if (_pass == null)
            {
                return;
            }

            _budget = FrameBudget.Start();
            bool more = false;
            try
            {
                more = _pass.MoveNext();
            }
            finally
            {
                if (!more)
                {
                    Stop();
                }
            }
        }

        private void Stop()
        {
            _pass?.Dispose();
            _pass = null;
            _comparing = false;
        }

        /// <summary>
        ///     Adds the warning icons this owner has now, by owner and icon prefab.
        /// </summary>
        private void Read(Entity owner, Dictionary<IconKey, Shown> icons)
        {
            // it can be gone since the pass began
            if (!EntityManager.HasBuffer<IconElement>(owner) || EntityManager.HasComponent<Deleted>(owner))
            {
                return;
            }

            DynamicBuffer<IconElement> elements = EntityManager.GetBuffer<IconElement>(owner, true);
            for (int i = 0; i < elements.Length; i++)
            {
                Entity entity = elements[i].m_Icon;
                if (!EntityManager.Exists(entity) || !EntityManager.HasComponent<Icon>(entity) ||
                    !EntityManager.HasComponent<PrefabRef>(entity) || EntityManager.HasComponent<Temp>(entity) ||
                    EntityManager.HasComponent<Deleted>(entity))
                {
                    continue;
                }

                Icon icon = EntityManager.GetComponentData<Icon>(entity);
                Entity prefab = EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                if (icon.m_ClusterLayer != IconClusterLayer.Default || icon.m_Priority < IconPriority.Info ||
                    !IsShared(prefab))
                {
                    continue;
                }

                bool secondary = (icon.m_Flags & IconFlags.SecondaryLocation) != 0;
                bool hasTarget = EntityManager.HasComponent<Target>(entity);
                icons[new IconKey(owner, prefab, secondary)] = new Shown
                {
                    Target = hasTarget ? EntityManager.GetComponentData<Target>(entity).m_Target : Entity.Null,
                    Priority = icon.m_Priority,
                    Elsewhere = hasTarget || (icon.m_Flags & IconFlags.CustomLocation) != 0,
                    Location = icon.m_Location
                };
            }
        }

        /// <summary>
        ///     Not the errors of a player's own tool, and not the level-up icons, which come with the level-ups.
        /// </summary>
        private bool IsShared(Entity prefab)
        {
            if (_shared.TryGetValue(prefab, out bool shared))
            {
                return shared;
            }

            shared = !EntityManager.HasComponent<ToolErrorData>(prefab);
            if (shared && !_buildingConfiguration.IsEmptyIgnoreFilter)
            {
                object configuration = _buildingConfiguration.GetSingleton<BuildingConfigurationData>();
                shared = !typeof(BuildingConfigurationData).GetFields(BindingFlags.Instance | BindingFlags.Public).Any(field =>
                    field.FieldType == typeof(Entity) && field.Name.Contains("Level") && (Entity)field.GetValue(configuration) == prefab);
            }

            _shared[prefab] = shared;
            return shared;
        }

        // ---------- host ----------

        private IEnumerator<bool> Send(float now)
        {
            var current = new Dictionary<IconKey, KeyValuePair<AlertData, string>>();
            var icons = new Dictionary<IconKey, Shown>();
            using (NativeArray<Entity> owners = _owners.ToEntityArray(Allocator.Persistent))
            {
                for (int i = 0; i < owners.Length; i++)
                {
                    if (_budget.Spent)
                    {
                        yield return true;
                    }

                    icons.Clear();
                    Read(owners[i], icons);
                    foreach (KeyValuePair<IconKey, Shown> icon in icons)
                    {
                        Describe(icon.Key, icon.Value, current);
                    }
                }
            }

            SendChanges(now, current);
        }

        private void Describe(IconKey key, Shown icon, Dictionary<IconKey, KeyValuePair<AlertData, string>> current)
        {
            if (_sent != null && _sent.TryGetValue(key, out KeyValuePair<AlertData, string> known) &&
                known.Key.Priority == (byte)icon.Priority)
            {
                current[key] = known;
                return;
            }

            NetRef owner = NetRefs.Describe(EntityManager, key.Owner, _prefabSystem);
            string name = PrefabLookup.Name(_prefabSystem, key.Prefab);
            if (owner.Kind != 0 && name != null)
            {
                current[key] = new KeyValuePair<AlertData, string>(new AlertData
                {
                    Owner = owner, Priority = (byte)icon.Priority, Secondary = key.Secondary,
                    Location = icon.Elsewhere ? NetRefs.F(icon.Location) : null
                }, name);
            }
        }

        private void SendChanges(float now, Dictionary<IconKey, KeyValuePair<AlertData, string>> current)
        {
            if (now - _lastComplete >= CompleteInterval || _sent == null)
            {
                _lastComplete = now;
                List<KeyValuePair<AlertData, string>> all = current.Values.ToList();
                int start = 0;
                do
                {
                    int count = Math.Min(AlertsPerCommand, all.Count - start);
                    AlertsCommand part = Build(all.GetRange(start, count), new List<KeyValuePair<AlertData, string>>());
                    part.Complete = true;
                    part.First = start == 0;
                    start += count;
                    part.Last = start >= all.Count;
                    Command.SendToAll?.Invoke(part);
                } while (start < all.Count);
            }
            else
            {
                List<KeyValuePair<AlertData, string>> added = current
                    .Where(icon => !_sent.TryGetValue(icon.Key, out var old) || old.Key != icon.Value.Key).Select(icon => icon.Value).ToList();
                List<KeyValuePair<AlertData, string>> removed = _sent
                    .Where(icon => !current.ContainsKey(icon.Key)).Select(icon => icon.Value).ToList();
                for (int i = 0; i < Math.Max(added.Count, removed.Count); i += AlertsPerCommand)
                {
                    Command.SendToAll?.Invoke(Build(added.Skip(i).Take(AlertsPerCommand).ToList(),
                        removed.Skip(i).Take(AlertsPerCommand).ToList()));
                }
            }

            _sent = current;
        }

        private static AlertsCommand Build(List<KeyValuePair<AlertData, string>> added, List<KeyValuePair<AlertData, string>> removed)
        {
            var icons = new List<string>();
            AlertData[] Number(List<KeyValuePair<AlertData, string>> alerts) => alerts.ConvertAll(alert =>
            {
                int index = icons.IndexOf(alert.Value);
                if (index < 0)
                {
                    index = icons.Count;
                    icons.Add(alert.Value);
                }

                return new AlertData
                {
                    Owner = alert.Key.Owner, Icon = index, Priority = alert.Key.Priority,
                    Secondary = alert.Key.Secondary, Location = alert.Key.Location
                };
            }).ToArray();

            AlertData[] addedAlerts = Number(added);
            AlertData[] removedAlerts = Number(removed);
            return new AlertsCommand { Icons = icons.ToArray(), Added = addedAlerts, Removed = removedAlerts };
        }

        // ---------- joiner ----------

        private Dictionary<string, Wanted> FromCity()
        {
            var icons = new Dictionary<IconKey, Shown>();
            using (NativeArray<Entity> owners = _owners.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity owner in owners)
                {
                    Read(owner, icons);
                }
            }

            var alerts = new Dictionary<string, Wanted>();
            foreach (KeyValuePair<IconKey, Shown> icon in icons)
            {
                NetRef owner = NetRefs.Describe(EntityManager, icon.Key.Owner, _prefabSystem);
                string name = PrefabLookup.Name(_prefabSystem, icon.Key.Prefab);
                if (owner.Kind == 0 || name == null)
                {
                    continue;
                }

                var alert = new AlertData
                {
                    Owner = owner, Priority = (byte)icon.Value.Priority, Secondary = icon.Key.Secondary,
                    Location = icon.Value.Elsewhere ? NetRefs.F(icon.Value.Location) : null
                };
                alerts[Key(alert, name)] = new Wanted
                {
                    Alert = alert, IconName = name, Owner = icon.Key.Owner, IconPrefab = icon.Key.Prefab
                };
            }

            return alerts;
        }

        private void Receive(AlertsCommand command)
        {
            if (command.Complete)
            {
                if (command.First)
                {
                    _incoming = new Dictionary<string, Wanted>();
                }

                if (_incoming == null)
                {
                    // the beginning went by while the city was loading
                    return;
                }

                Add(_incoming, command);
                if (command.Last)
                {
                    _wanted = _incoming;
                    _incoming = null;
                }
            }
            else
            {
                foreach (AlertData alert in command.Removed)
                {
                    _wanted.Remove(Key(alert, command.Icons[alert.Icon]));
                }

                Add(_wanted, command);
            }
        }

        private void Add(Dictionary<string, Wanted> alerts, AlertsCommand command)
        {
            foreach (AlertData alert in command.Added)
            {
                string icon = command.Icons[alert.Icon];
                string key = Key(alert, icon);
                _wanted.TryGetValue(key, out Wanted known);
                alerts[key] = new Wanted
                {
                    Alert = alert, IconName = icon, Owner = known?.Owner ?? Entity.Null, IconPrefab = known?.IconPrefab ?? Entity.Null
                };
            }
        }

        /// <summary>
        ///     By place, not by building: a building changes its prefab when it levels up.
        /// </summary>
        private static string Key(AlertData alert, string icon)
        {
            NetRef owner = alert.Owner;
            string place = string.Join(",", owner.A.Concat(owner.B ?? new float[0]).Select(v => (int)Math.Round(v * 10f)));
            return $"{owner.Kind}|{place}|{icon}|{alert.Secondary}";
        }

        private IEnumerator<bool> Show()
        {
            var shown = new Dictionary<IconKey, Shown>();
            using (NativeArray<Entity> owners = _owners.ToEntityArray(Allocator.Persistent))
            {
                for (int i = 0; i < owners.Length; i++)
                {
                    if (_budget.Spent)
                    {
                        yield return true;
                    }

                    Read(owners[i], shown);
                }
            }

            _comparing = true;
            IconCommandBuffer commands = default;
            bool created = false;
            int changes = 0;
            var keep = new HashSet<IconKey>();
            foreach (Wanted wanted in _wanted.Values)
            {
                if (changes >= ChangesPerPass)
                {
                    // the rest follows in the next pass, and only then is it known what doesn't belong
                    yield break;
                }

                if (_budget.Spent)
                {
                    yield return true;
                    // the commands of the last frame have been carried out
                    created = false;
                }

                changes += wanted.Owner == Entity.Null ? 1 : 0;
                if (!Find(wanted))
                {
                    continue;
                }

                var key = new IconKey(wanted.Owner, wanted.IconPrefab, wanted.Alert.Secondary);
                keep.Add(key);
                if (shown.ContainsKey(key))
                {
                    continue;
                }

                if (!created)
                {
                    commands = _iconCommands.CreateCommandBuffer();
                    created = true;
                }

                changes++;
                var priority = (IconPriority)wanted.Alert.Priority;
                if (wanted.Alert.Location != null)
                {
                    commands.Add(wanted.Owner, wanted.IconPrefab, NetRefs.V3(wanted.Alert.Location), priority,
                        IconClusterLayer.Default, IconFlags.IgnoreTarget | key.Flags, Entity.Null, false, false, false, 0f);
                }
                else
                {
                    commands.Add(wanted.Owner, wanted.IconPrefab, priority,
                        IconClusterLayer.Default, IconFlags.IgnoreTarget | key.Flags, Entity.Null, false, false, false, 0f);
                }
            }

            foreach (KeyValuePair<IconKey, Shown> icon in shown)
            {
                if (keep.Contains(icon.Key))
                {
                    continue;
                }

                if (changes++ >= ChangesPerPass)
                {
                    yield break;
                }

                if (_budget.Spent)
                {
                    yield return true;
                    created = false;
                }

                if (!created)
                {
                    commands = _iconCommands.CreateCommandBuffer();
                    created = true;
                }

                commands.Remove(icon.Key.Owner, icon.Key.Prefab, icon.Value.Target, icon.Key.Flags);
            }
        }

        private bool Find(Wanted wanted)
        {
            if (wanted.IconPrefab == Entity.Null)
            {
                wanted.IconPrefab = PrefabLookup.Find(EntityManager, _prefabSystem, wanted.IconName);
                if (wanted.IconPrefab == Entity.Null || !EntityManager.HasComponent<NotificationIconData>(wanted.IconPrefab))
                {
                    wanted.IconPrefab = Entity.Null;
                    return false;
                }
            }

            if (wanted.Owner == Entity.Null || !EntityManager.Exists(wanted.Owner) || EntityManager.HasComponent<Deleted>(wanted.Owner))
            {
                bool found = wanted.Alert.Owner.Kind == 3
                    ? NetRefs.ResolveBuilding(EntityManager, wanted.Alert.Owner, out wanted.Owner, _prefabSystem)
                    : NetRefs.Resolve(EntityManager, wanted.Alert.Owner, out wanted.Owner, _prefabSystem);
                if (!found)
                {
                    wanted.Owner = Entity.Null;
                }
            }

            return wanted.Owner != Entity.Null;
        }
    }
}
