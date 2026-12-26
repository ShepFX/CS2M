using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    /// </summary>
    public partial class AlertSyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<AlertsCommand> Pending = new InboundQueue<AlertsCommand>("AlertSyncSystem", 1024, 64);

        private const float SendInterval = 2f;
        private const float CompleteInterval = 30f;
        private const float ShowInterval = 1f;
        private const int AlertsPerCommand = 500;

        private struct Shown
        {
            public Entity Icon;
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

        // host: what the joiners were told
        private Dictionary<KeyValuePair<Entity, Entity>, KeyValuePair<AlertData, string>> _sent;
        private float _lastSend;
        private float _lastComplete;

        // joiner: the host's icons; null until the first complete list
        private Dictionary<string, Wanted> _wanted;
        private Dictionary<string, Wanted> _incoming;
        private float _lastShow;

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
                    if (now - _lastSend >= SendInterval)
                    {
                        _lastSend = now;
                        Send(now);
                    }

                    break;
                case MultiplayerRole.Client:
                    while (Pending.TryDequeue(out AlertsCommand command))
                    {
                        Receive(command);
                    }

                    if (_wanted != null && now - _lastShow >= ShowInterval)
                    {
                        _lastShow = now;
                        Show();
                    }

                    break;
                default:
                    _sent = null;
                    _wanted = null;
                    _incoming = null;
                    _lastComplete = 0f;
                    _shared.Clear();
                    break;
            }
        }

        // ---------- both sides ----------

        /// <summary>
        ///     The warning icons in this city now, by owner and icon prefab.
        /// </summary>
        private Dictionary<KeyValuePair<Entity, Entity>, Shown> Read()
        {
            var icons = new Dictionary<KeyValuePair<Entity, Entity>, Shown>();
            using (NativeArray<Entity> owners = _owners.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity owner in owners)
                {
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
                        if (icon.m_ClusterLayer != IconClusterLayer.Default || icon.m_Priority < IconPriority.Problem ||
                            !IsShared(prefab))
                        {
                            continue;
                        }

                        icons[new KeyValuePair<Entity, Entity>(owner, prefab)] = new Shown
                        {
                            Icon = entity,
                            Priority = icon.m_Priority,
                            Elsewhere = EntityManager.HasComponent<Target>(entity) || (icon.m_Flags & IconFlags.CustomLocation) != 0,
                            Location = icon.m_Location
                        };
                    }
                }
            }

            return icons;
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

        private void Send(float now)
        {
            var current = new Dictionary<KeyValuePair<Entity, Entity>, KeyValuePair<AlertData, string>>();
            foreach (KeyValuePair<KeyValuePair<Entity, Entity>, Shown> icon in Read())
            {
                if (_sent != null && _sent.TryGetValue(icon.Key, out KeyValuePair<AlertData, string> known) &&
                    known.Key.Priority == (byte)icon.Value.Priority)
                {
                    current[icon.Key] = known;
                    continue;
                }

                NetRef owner = NetRefs.Describe(EntityManager, icon.Key.Key, _prefabSystem);
                string name = PrefabLookup.Name(_prefabSystem, icon.Key.Value);
                if (owner.Kind != 0 && name != null)
                {
                    current[icon.Key] = new KeyValuePair<AlertData, string>(new AlertData
                    {
                        Owner = owner, Priority = (byte)icon.Value.Priority,
                        Location = icon.Value.Elsewhere ? NetRefs.F(icon.Value.Location) : null
                    }, name);
                }
            }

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
                    Owner = alert.Key.Owner, Icon = index, Priority = alert.Key.Priority, Location = alert.Key.Location
                };
            }).ToArray();

            AlertData[] addedAlerts = Number(added);
            AlertData[] removedAlerts = Number(removed);
            return new AlertsCommand { Icons = icons.ToArray(), Added = addedAlerts, Removed = removedAlerts };
        }

        // ---------- joiner ----------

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
            else if (_wanted != null)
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
                Wanted known = null;
                _wanted?.TryGetValue(key, out known);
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
            return $"{owner.Kind}|{place}|{icon}";
        }

        private void Show()
        {
            Dictionary<KeyValuePair<Entity, Entity>, Shown> shown = Read();
            IconCommandBuffer commands = default;
            bool created = false;
            var keep = new HashSet<KeyValuePair<Entity, Entity>>();
            foreach (Wanted wanted in _wanted.Values)
            {
                if (!Find(wanted))
                {
                    continue;
                }

                var key = new KeyValuePair<Entity, Entity>(wanted.Owner, wanted.IconPrefab);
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

                var priority = (IconPriority)wanted.Alert.Priority;
                if (wanted.Alert.Location != null)
                {
                    commands.Add(wanted.Owner, wanted.IconPrefab, NetRefs.V3(wanted.Alert.Location), priority,
                        IconClusterLayer.Default, IconFlags.IgnoreTarget, Entity.Null, false, false, false, 0f);
                }
                else
                {
                    commands.Add(wanted.Owner, wanted.IconPrefab, priority,
                        IconClusterLayer.Default, IconFlags.IgnoreTarget, Entity.Null, false, false, false, 0f);
                }
            }

            foreach (KeyValuePair<KeyValuePair<Entity, Entity>, Shown> icon in shown)
            {
                if (keep.Contains(icon.Key))
                {
                    continue;
                }

                if (!created)
                {
                    commands = _iconCommands.CreateCommandBuffer();
                    created = true;
                }

                Entity target = EntityManager.HasComponent<Target>(icon.Value.Icon)
                    ? EntityManager.GetComponentData<Target>(icon.Value.Icon).m_Target
                    : Entity.Null;
                commands.Remove(icon.Key.Key, icon.Key.Value, target, default(IconFlags));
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
