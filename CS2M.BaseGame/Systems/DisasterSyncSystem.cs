using System;
using System.Collections.Generic;
using System.Reflection;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Common;
using Game.Events;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Event = Game.Common.Event;
using WeatherPhenomenon = Game.Events.WeatherPhenomenon;
using WaterLevelChange = Game.Events.WaterLevelChange;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Storms, tornadoes and tsunamis. The host sends where each one is and how strong; the joiners' games run
    ///     the same ones, and are kept at the host's position. Also switches off what would start disasters or do
    ///     damage by chance on a joiner; the damage comes from the host (<see cref="HazardSyncSystem" />).
    ///     Runs in Modification1, before the game's systems that set up new events.
    /// </summary>
    public partial class DisasterSyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<DisastersCommand> Pending = new InboundQueue<DisastersCommand>("DisasterSyncSystem", 64, 8);

        private const float ActiveInterval = 1f;
        private const float QuietInterval = 10f;

        // farther apart than this (metres), a storm here jumps to the host's position instead of drifting there
        private const float JumpDistance = 300f;
        private const float Drift = 0.3f;

        private static readonly PropertyInfo NoRainDays = typeof(FireHazardSystem).GetProperty("noRainDays");

        private GameSystemBase[] _hostDecides;
        private FireHazardSystem _fireHazardSystem;
        private SimulationSystem _simulationSystem;
        private PrefabSystem _prefabSystem;
        private EntityQuery _weather;
        private EntityQuery _waves;
        private EntityQuery _facingWeather;
        private EntityQuery _flooded;
        private bool _disabledHere;

        // host
        private float _lastSend;
        private bool _wasActive;

        // joiner: the host's events and what stands for them here
        private readonly Dictionary<long, Entity> _events = new Dictionary<long, Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();
            // FireHazardSystem, which starts fires, is switched off by HostAuthoritySystem
            _hostDecides = new GameSystemBase[]
            {
                World.GetOrCreateSystemManaged<FireSimulationSystem>(),
                World.GetOrCreateSystemManaged<WeatherHazardSystem>(),
                World.GetOrCreateSystemManaged<WeatherDamageSystem>(),
                World.GetOrCreateSystemManaged<FloodCheckSystem>(),
                World.GetOrCreateSystemManaged<WaterDamageSystem>()
            };
            _fireHazardSystem = World.GetOrCreateSystemManaged<FireHazardSystem>();
            _simulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _weather = Events(ComponentType.ReadOnly<WeatherPhenomenon>());
            _waves = Events(ComponentType.ReadOnly<WaterLevelChange>());
            _facingWeather = GetEntityQuery(ComponentType.ReadOnly<FacingWeather>());
            _flooded = GetEntityQuery(ComponentType.ReadOnly<Flooded>());
        }

        private EntityQuery Events(ComponentType kind) => GetEntityQuery(kind, ComponentType.ReadOnly<Duration>(),
            ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());

        protected override void OnUpdate()
        {
            MultiplayerRole role = Command.CurrentRole;
            SetSimulationDecisions(role != MultiplayerRole.Client);
            switch (role)
            {
                case MultiplayerRole.Server:
                    Pending.Clear();
                    Send();
                    break;
                case MultiplayerRole.Client:
                    while (Pending.TryDequeue(out DisastersCommand command))
                    {
                        try
                        {
                            Receive(command);
                        }
                        catch (Exception e)
                        {
                            Inbound.Failed(nameof(DisasterSyncSystem), e);
                        }
                    }

                    break;
                default:
                    _events.Clear();
                    _wasActive = false;
                    _lastSend = 0f;
                    break;
            }
        }

        private void SetSimulationDecisions(bool enabled)
        {
            if (enabled != _disabledHere)
            {
                return;
            }

            foreach (GameSystemBase system in _hostDecides)
            {
                system.Enabled = enabled;
            }

            _disabledHere = !enabled;
            if (!enabled)
            {
                // left in the city the host sent; the systems that would end them are off
                EntityManager.RemoveComponent<FacingWeather>(_facingWeather);
                EntityManager.RemoveComponent<Flooded>(_flooded);
            }
        }

        // ---------- host ----------

        private void Send()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            bool active = !_weather.IsEmptyIgnoreFilter || !_waves.IsEmptyIgnoreFilter;
            // once more when the last one is over
            if (now - _lastSend < (active || _wasActive ? ActiveInterval : QuietInterval))
            {
                return;
            }

            _lastSend = now;
            _wasActive = active;
            var command = new DisastersCommand
            {
                Weather = new WeatherData[0], Waves = new WaveData[0], DaysWithoutRain = _fireHazardSystem.noRainDays
            };
            if (active)
            {
                command.Weather = ReadWeather().ToArray();
                command.Waves = ReadWaves().ToArray();
            }

            Command.SendToAll?.Invoke(command);
        }

        private List<WeatherData> ReadWeather()
        {
            var all = new List<WeatherData>();
            using (NativeArray<Entity> entities = _weather.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    WeatherPhenomenon weather = EntityManager.GetComponentData<WeatherPhenomenon>(entity);
                    string prefab = PrefabLookup.Name(_prefabSystem, EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab);
                    // no size yet: the game sets it up later this frame
                    if (prefab == null || weather.m_PhenomenonRadius <= 0f)
                    {
                        continue;
                    }

                    Duration duration = EntityManager.GetComponentData<Duration>(entity);
                    all.Add(new WeatherData
                    {
                        Event = HazardSyncSystem.Id(entity), Prefab = prefab,
                        Start = FromNow(duration.m_StartFrame), End = FromNow(duration.m_EndFrame),
                        Position = NetRefs.F(weather.m_PhenomenonPosition), Hotspot = NetRefs.F(weather.m_HotspotPosition),
                        Velocity = NetRefs.F(weather.m_HotspotVelocity), Radius = weather.m_PhenomenonRadius,
                        HotspotRadius = weather.m_HotspotRadius, Intensity = weather.m_Intensity
                    });
                }
            }

            return all;
        }

        private List<WaveData> ReadWaves()
        {
            var all = new List<WaveData>();
            using (NativeArray<Entity> entities = _waves.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    Duration duration = EntityManager.GetComponentData<Duration>(entity);
                    string prefab = PrefabLookup.Name(_prefabSystem, EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab);
                    if (prefab == null || duration.m_EndFrame == 0)
                    {
                        continue;
                    }

                    WaterLevelChange wave = EntityManager.GetComponentData<WaterLevelChange>(entity);
                    all.Add(new WaveData
                    {
                        Event = HazardSyncSystem.Id(entity), Prefab = prefab,
                        Start = FromNow(duration.m_StartFrame), End = FromNow(duration.m_EndFrame),
                        MaxIntensity = wave.m_MaxIntensity, DangerHeight = wave.m_DangerHeight,
                        Direction = new[] { wave.m_Direction.x, wave.m_Direction.y }
                    });
                }
            }

            return all;
        }

        private int FromNow(uint frame) => (int)(frame - (long)_simulationSystem.frameIndex);

        // ---------- joiner ----------

        private void Receive(DisastersCommand command)
        {
            NoRainDays?.SetValue(_fireHazardSystem, command.DaysWithoutRain);
            var active = new HashSet<Entity>();
            foreach (WeatherData weather in command.Weather)
            {
                Entity entity = Find(weather.Event, weather.Prefab, _weather, ComponentType.ReadOnly<WeatherPhenomenon>(), active, out bool created);
                if (entity != Entity.Null)
                {
                    active.Add(entity);
                    EntityManager.SetComponentData(entity, Lasting(weather.Start, weather.End));
                    Follow(entity, weather, created);
                }
            }

            foreach (WaveData wave in command.Waves)
            {
                Entity entity = Find(wave.Event, wave.Prefab, _waves, ComponentType.ReadOnly<WaterLevelChange>(), active, out _);
                if (entity != Entity.Null)
                {
                    // a new one gets random values from the game this frame; the next command puts that right
                    active.Add(entity);
                    EntityManager.SetComponentData(entity, Lasting(wave.Start, wave.End));
                    WaterLevelChange change = EntityManager.GetComponentData<WaterLevelChange>(entity);
                    change.m_MaxIntensity = wave.MaxIntensity;
                    change.m_DangerHeight = wave.DangerHeight;
                    change.m_Direction = new float2(wave.Direction[0], wave.Direction[1]);
                    EntityManager.SetComponentData(entity, change);
                }
            }

            End(_weather, active);
            End(_waves, active);
        }

        private Duration Lasting(int start, int end)
        {
            // 0 means not set yet
            long now = _simulationSystem.frameIndex;
            return new Duration { m_StartFrame = (uint)Math.Max(1L, now + start), m_EndFrame = (uint)Math.Max(1L, now + end) };
        }

        private Entity Find(long id, string prefabName, EntityQuery here, ComponentType kind, HashSet<Entity> taken, out bool created)
        {
            created = false;
            if (_events.TryGetValue(id, out Entity known))
            {
                // over a moment earlier here: not a second time
                return EntityManager.Exists(known) && !EntityManager.HasComponent<Deleted>(known) ? known : Entity.Null;
            }

            Entity prefab = PrefabLookup.Find(EntityManager, _prefabSystem, prefabName);
            if (prefab == Entity.Null || !EntityManager.HasComponent<EventData>(prefab))
            {
                return Entity.Null;
            }

            // one that came with the city
            using (NativeArray<Entity> entities = here.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!taken.Contains(entity) && !_events.ContainsValue(entity) &&
                        EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab == prefab)
                    {
                        _events[id] = entity;
                        return entity;
                    }
                }
            }

            Entity started = HazardSyncSystem.Create(EntityManager, EntityManager.GetComponentData<EventData>(prefab).m_Archetype);
            if (!EntityManager.HasComponent(started, kind) || !EntityManager.HasComponent<Duration>(started))
            {
                EntityManager.DestroyEntity(started);
                return Entity.Null;
            }

            EntityManager.SetComponentData(started, new PrefabRef(prefab));
            _events[id] = started;
            created = true;
            BaseGameLog.Info($"Disaster on the host: {prefabName}");
            return started;
        }

        private void Follow(Entity entity, WeatherData host, bool created)
        {
            WeatherPhenomenon weather = EntityManager.GetComponentData<WeatherPhenomenon>(entity);
            float3 position = NetRefs.V3(host.Position);
            float3 hotspot = NetRefs.V3(host.Hotspot);
            bool jump = created || math.distance(weather.m_HotspotPosition.xz, hotspot.xz) > JumpDistance;
            weather.m_PhenomenonPosition = jump ? position : math.lerp(weather.m_PhenomenonPosition, position, Drift);
            weather.m_HotspotPosition = jump ? hotspot : math.lerp(weather.m_HotspotPosition, hotspot, Drift);
            weather.m_HotspotVelocity = NetRefs.V3(host.Velocity);
            weather.m_PhenomenonRadius = host.Radius;
            weather.m_HotspotRadius = host.HotspotRadius;
            weather.m_Intensity = host.Intensity;
            EntityManager.SetComponentData(entity, weather);
        }

        /// <summary>
        ///     Lets the game here end what the host no longer has.
        /// </summary>
        private void End(EntityQuery here, HashSet<Entity> active)
        {
            using (NativeArray<Entity> entities = here.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    Duration duration = EntityManager.GetComponentData<Duration>(entity);
                    uint now = _simulationSystem.frameIndex;
                    if (!active.Contains(entity) && duration.m_EndFrame >= now)
                    {
                        duration.m_EndFrame = math.max(2u, now) - 1u;
                        // the game subtracts this delay from the length of a wave, which must not get below 0
                        uint delay = (uint)WaterLevelChangeSystem.TsunamiEndDelay;
                        uint latest = duration.m_EndFrame > delay ? duration.m_EndFrame - delay : 1u;
                        duration.m_StartFrame = math.min(duration.m_StartFrame, latest);
                        EntityManager.SetComponentData(entity, duration);
                    }
                }
            }
        }
    }

    /// <summary>
    ///     Joiners only. Storms still move over the city here, with lightning, and would set fire to and damage what
    ///     they hit by chance. Of the game's messages about that, only those that match the host are let through.
    ///     Runs in Modification2 and Modification4, just before the game acts on them.
    /// </summary>
    public partial class HazardGateSystem : GameSystemBase
    {
        private EntityQuery _ignite;
        private EntityQuery _damage;
        private EntityQuery _destroy;
        private EntityQuery _exposure;

        protected override void OnCreate()
        {
            base.OnCreate();
            _ignite = GetEntityQuery(ComponentType.ReadOnly<Event>(), ComponentType.ReadOnly<Ignite>());
            _damage = GetEntityQuery(ComponentType.ReadOnly<Event>(), ComponentType.ReadOnly<Damage>());
            _destroy = GetEntityQuery(ComponentType.ReadOnly<Event>(), ComponentType.ReadOnly<Destroy>());
            // buildings in a storm or under water: only the damage systems, which are off here, use and end that
            _exposure = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Event>() },
                Any = new[] { ComponentType.ReadOnly<FaceWeather>(), ComponentType.ReadOnly<Submerge>() }
            });
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole != MultiplayerRole.Client)
            {
                return;
            }

            if (!_exposure.IsEmptyIgnoreFilter)
            {
                EntityManager.DestroyEntity(_exposure);
            }

            // vehicles too: without the fire system nothing would ever put them out
            Filter<Ignite>(_ignite, ignite => HazardSyncSystem.IsBurning(ignite.m_Target));
            // collisions may still damage and wreck vehicles
            Filter<Damage>(_damage, damage => !IsStatic(damage.m_Object));
            Filter<Destroy>(_destroy, destroy => HazardSyncSystem.IsDestroyed(destroy.m_Object) || !IsStatic(destroy.m_Object));
        }

        private bool IsStatic(Entity entity) => EntityManager.Exists(entity) && EntityManager.HasComponent<Static>(entity);

        private void Filter<T>(EntityQuery query, Func<T, bool> allowed) where T : unmanaged, IComponentData
        {
            if (query.IsEmptyIgnoreFilter)
            {
                return;
            }

            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!allowed(EntityManager.GetComponentData<T>(entity)))
                    {
                        EntityManager.DestroyEntity(entity);
                    }
                }
            }
        }
    }
}
