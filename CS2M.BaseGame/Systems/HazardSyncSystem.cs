using System;
using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Areas;
using Game.Buildings;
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
using FireEvent = Game.Prefabs.FireData;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Fires, damage and ruins. The host's game decides what catches fire, how it burns and what collapses, and
    ///     tells the joiners; their own systems for that are off (<see cref="DisasterSyncSystem" />). The joiners put
    ///     the same state on their buildings and trees, so the game shows flames, smoke, collapse and ruins as usual.
    ///     Fire engines drive on every PC by themselves, but only the host's put anything out.
    ///     Runs in Modification1: what it creates is handled by the game's own systems later in the same frame.
    /// </summary>
    public partial class HazardSyncSystem : GameSystemBase
    {
        public static readonly InboundQueue<CommandBase> Pending = new InboundQueue<CommandBase>("HazardSyncSystem", 1024, 16);

        private const float SendInterval = 1f;
        private const int ThingsPerCommand = 500;

        // joiner: fire engines here lower the fire a little between the host's updates
        private const float HoldInterval = 0.25f;

        // the game asks for a fire engine again this often (simulation frames)
        private const uint RequestInterval = 128;

        // what a player here rebuilt stays rebuilt until the host has heard of it
        private const float RebuiltInterval = 10f;

        private static readonly HashSet<Entity> BurningHere = new HashSet<Entity>();
        private static readonly HashSet<Entity> DestroyedHere = new HashSet<Entity>();
        private static readonly Dictionary<Entity, float> Rebuilt = new Dictionary<Entity, float>();

        private sealed class Held
        {
            public HazardData Data;
            public uint LastRequest;
        }

        private sealed class Known
        {
            public NetRef Target;
            public bool Destroyed;
        }

        private PrefabSystem _prefabSystem;
        private SimulationSystem _simulationSystem;
        private EntityQuery _hazards;
        private EntityQuery _fires;
        private EntityQuery _buildingConfiguration;
        private EntityArchetype _ignite;
        private EntityArchetype _destroy;
        private EntityArchetype _rescueRequest;

        // host
        private readonly HazardPlan<Entity> _plan = new HazardPlan<Entity>();
        private readonly Dictionary<Entity, Known> _known = new Dictionary<Entity, Known>();
        private float _lastSend;

        // joiner
        private readonly Dictionary<Entity, Held> _held = new Dictionary<Entity, Held>();
        private readonly Dictionary<long, Entity> _events = new Dictionary<long, Entity>();
        private HashSet<Entity> _confirmed;
        private float _lastHold;

        /// <summary>Joiner: whether the host says this burns.</summary>
        public static bool IsBurning(Entity target) => BurningHere.Contains(target);

        /// <summary>Joiner: whether the host says this is destroyed.</summary>
        public static bool IsDestroyed(Entity target) => DestroyedHere.Contains(target);

        /// <summary>A player rebuilt this here: ignore for a moment that the host still has a ruin.</summary>
        public static void MarkRebuilt(Entity building)
        {
            Rebuilt[building] = UnityEngine.Time.realtimeSinceStartup + RebuiltInterval;
            DestroyedHere.Remove(building);
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _simulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            // buildings, trees and props; vehicles drive on their own in every game
            _hazards = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Static>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                Any = new[] { ComponentType.ReadOnly<OnFire>(), ComponentType.ReadOnly<Damaged>(), ComponentType.ReadOnly<Destroyed>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _fires = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<OnFire>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _buildingConfiguration = GetEntityQuery(ComponentType.ReadOnly<BuildingConfigurationData>());
            _ignite = EntityManager.CreateArchetype(ComponentType.ReadWrite<Event>(), ComponentType.ReadWrite<Ignite>());
            _destroy = EntityManager.CreateArchetype(ComponentType.ReadWrite<Event>(), ComponentType.ReadWrite<Destroy>());
            _rescueRequest = EntityManager.CreateArchetype(ComponentType.ReadWrite<ServiceRequest>(),
                ComponentType.ReadWrite<FireRescueRequest>(), ComponentType.ReadWrite<RequestGroup>());
        }

        protected override void OnUpdate()
        {
            MultiplayerRole role = Command.CurrentRole;
            if (role == MultiplayerRole.None)
            {
                Reset();
                return;
            }

            while (Pending.TryDequeue(out CommandBase command))
            {
                try
                {
                    switch (command)
                    {
                        case HazardsCommand hazards when role == MultiplayerRole.Client:
                            Receive(hazards);
                            break;
                        case RebuildCommand rebuild:
                            Rebuild(rebuild);
                            break;
                    }
                }
                catch (Exception e)
                {
                    Inbound.Failed(nameof(HazardSyncSystem), e);
                }
            }

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (role == MultiplayerRole.Server && now - _lastSend >= SendInterval)
            {
                _lastSend = now;
                Send(now);
            }
            else if (role == MultiplayerRole.Client && now - _lastHold >= HoldInterval)
            {
                _lastHold = now;
                Hold();
            }
        }

        private void Reset()
        {
            _plan.Reset();
            _known.Clear();
            _held.Clear();
            _events.Clear();
            _confirmed = null;
            BurningHere.Clear();
            DestroyedHere.Clear();
            Rebuilt.Clear();
        }

        internal static Entity Create(EntityManager em, EntityArchetype archetype)
        {
            using (NativeArray<Entity> created = em.CreateEntity(archetype, 1, Allocator.Temp))
            {
                return created[0];
            }
        }

        private bool Live(Entity entity) =>
            entity != Entity.Null && EntityManager.Exists(entity) && !EntityManager.HasComponent<Deleted>(entity);

        // ---------- host ----------

        private void Send(float now)
        {
            var current = new Dictionary<Entity, HazardState>();
            using (NativeArray<Entity> entities = _hazards.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!EntityManager.HasComponent<Building>(entity) && IsPartOfRuin(entity))
                    {
                        continue;
                    }

                    current[entity] = Read(entity);
                }
            }

            _plan.Step(current, now);
            var things = new List<HazardData>();
            foreach (Entity gone in _plan.Gone)
            {
                if (_known.TryGetValue(gone, out Known known))
                {
                    _known.Remove(gone);
                    // a ruin that disappears was cleared: the joiner's game removes it too. The rest is repaired
                    bool cleared = known.Destroyed && !Live(gone);
                    things.Add(new HazardData { Target = known.Target, Fire = -1f, Destroyed = cleared, Cleared = cleared ? 1f : 0f });
                }
            }

            foreach (Entity entity in _plan.Send)
            {
                HazardData thing = Describe(entity, current[entity]);
                if (thing != null)
                {
                    things.Add(thing);
                }
            }

            foreach (KeyValuePair<Entity, HazardState> thing in current)
            {
                // also what isn't sent now: by the time it is gone it can't be described any more
                if (!_known.TryGetValue(thing.Key, out Known known))
                {
                    NetRef target = NetRefs.Describe(EntityManager, thing.Key, _prefabSystem);
                    if (target.Kind != 3 || target.Prefab == null)
                    {
                        continue;
                    }

                    _known[thing.Key] = known = new Known { Target = target };
                }

                known.Destroyed = thing.Value.Destroyed;
            }

            if (things.Count == 0 && !_plan.First && !_plan.Last)
            {
                return;
            }

            int start = 0;
            do
            {
                int count = Math.Min(ThingsPerCommand, things.Count - start);
                Command.SendToAll?.Invoke(new HazardsCommand
                {
                    Things = things.GetRange(start, count).ToArray(),
                    First = _plan.First && start == 0,
                    Last = _plan.Last && start + count >= things.Count
                });
                start += count;
            } while (start < things.Count);
        }

        /// <summary>
        ///     The parts of a destroyed building are destroyed with it, in every game.
        /// </summary>
        private bool IsPartOfRuin(Entity entity)
        {
            if (!EntityManager.HasComponent<Destroyed>(entity) || !EntityManager.HasComponent<Owner>(entity))
            {
                return false;
            }

            Entity owner = EntityManager.GetComponentData<Owner>(entity).m_Owner;
            return EntityManager.Exists(owner) && EntityManager.HasComponent<Destroyed>(owner);
        }

        private HazardState Read(Entity entity)
        {
            var state = new HazardState();
            if (EntityManager.HasComponent<OnFire>(entity))
            {
                OnFire fire = EntityManager.GetComponentData<OnFire>(entity);
                state.Burning = true;
                state.Fire = fire.m_Intensity;
                state.Reported = EntityManager.Exists(fire.m_RescueRequest) &&
                                 EntityManager.HasComponent<FireRescueRequest>(fire.m_RescueRequest);
            }

            if (EntityManager.HasComponent<Damaged>(entity))
            {
                float3 damage = EntityManager.GetComponentData<Damaged>(entity).m_Damage;
                state.WeatherDamage = damage.x;
                state.FireDamage = damage.y;
                state.WaterDamage = damage.z;
            }

            if (EntityManager.HasComponent<Destroyed>(entity))
            {
                float cleared = EntityManager.GetComponentData<Destroyed>(entity).m_Cleared;
                state.Destroyed = true;
                state.Cleared = cleared < 0f ? -1f : math.min(1f, cleared);
            }

            return state;
        }

        private HazardData Describe(Entity entity, HazardState state)
        {
            NetRef target = NetRefs.Describe(EntityManager, entity, _prefabSystem);
            if (target.Kind != 3 || target.Prefab == null)
            {
                return null;
            }

            var thing = new HazardData
            {
                Target = target, Fire = state.Burning ? state.Fire : -1f, Reported = state.Reported,
                Destroyed = state.Destroyed, Cleared = state.Cleared
            };
            if (state.WeatherDamage != 0f || state.FireDamage != 0f || state.WaterDamage != 0f)
            {
                thing.Damage = new[] { state.WeatherDamage, state.FireDamage, state.WaterDamage };
            }

            Entity cause = CauseOf(entity);
            if (Live(cause) && EntityManager.HasComponent<PrefabRef>(cause))
            {
                thing.Event = Id(cause);
                thing.EventPrefab = PrefabLookup.Name(_prefabSystem, EntityManager.GetComponentData<PrefabRef>(cause).m_Prefab);
            }

            return thing;
        }

        private Entity CauseOf(Entity entity) =>
            EntityManager.HasComponent<OnFire>(entity) ? EntityManager.GetComponentData<OnFire>(entity).m_Event :
            EntityManager.HasComponent<Destroyed>(entity) ? EntityManager.GetComponentData<Destroyed>(entity).m_Event : Entity.Null;

        /// <summary>A number for one of the host's events, not used again for another one.</summary>
        internal static long Id(Entity entity) => ((long)entity.Index << 32) | (uint)entity.Version;

        // ---------- joiner ----------

        private void Receive(HazardsCommand command)
        {
            if (command.First)
            {
                _confirmed = new HashSet<Entity>();
            }

            foreach (HazardData thing in command.Things)
            {
                Entity entity = Find(thing.Target);
                if (entity == Entity.Null)
                {
                    // not here (yet); what burns or lies in ruins comes again
                    continue;
                }

                Apply(entity, thing);
                if (thing.Fire >= 0f)
                {
                    _confirmed?.Add(entity);
                }
            }

            if (command.Last && _confirmed != null)
            {
                using (NativeArray<Entity> burning = _fires.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity entity in burning)
                    {
                        if (!_confirmed.Contains(entity))
                        {
                            Extinguish(entity);
                        }
                    }
                }

                _confirmed = null;
            }
        }

        private Entity Find(NetRef target)
        {
            Entity prefab = PrefabLookup.Find(EntityManager, _prefabSystem, target.Prefab);
            if (prefab == Entity.Null)
            {
                return Entity.Null;
            }

            Entity entity;
            bool found = EntityManager.HasComponent<BuildingData>(prefab)
                ? NetRefs.ResolveBuilding(EntityManager, target, out entity, _prefabSystem)
                : NetRefs.Resolve(EntityManager, target, out entity, _prefabSystem);
            return found ? entity : Entity.Null;
        }

        private void Apply(Entity entity, HazardData thing)
        {
            if (thing.Destroyed && WasRebuiltHere(entity))
            {
                return;
            }

            bool destroyed = EntityManager.HasComponent<Destroyed>(entity);
            if (!thing.Destroyed)
            {
                Rebuilt.Remove(entity);
                DestroyedHere.Remove(entity);
                if (destroyed)
                {
                    Restore(EntityManager, entity, _buildingConfiguration);
                }
            }
            else
            {
                DestroyedHere.Add(entity);
                if (!destroyed)
                {
                    Entity destroy = Create(EntityManager, _destroy);
                    EntityManager.SetComponentData(destroy, new Destroy(entity, EventOf(thing, entity)));
                }
            }

            if (thing.Fire < 0f)
            {
                BurningHere.Remove(entity);
                Extinguish(entity);
            }
            else
            {
                BurningHere.Add(entity);
                if (!EntityManager.HasComponent<OnFire>(entity))
                {
                    // the game's own way to start a fire: it adds the flames and the entry in the event journal
                    Entity cause = EventOf(thing, entity);
                    Entity ignite = Create(EntityManager, _ignite);
                    EntityManager.SetComponentData(ignite, new Ignite { m_Target = entity, m_Event = cause, m_Intensity = thing.Fire });
                }
            }

            SetDamage(entity, thing.Damage);
            if (thing.Fire >= 0f || (thing.Destroyed && thing.Cleared < 1f))
            {
                if (_held.TryGetValue(entity, out Held held))
                {
                    held.Data = thing;
                }
                else
                {
                    _held[entity] = new Held { Data = thing };
                }
            }
            else
            {
                _held.Remove(entity);
            }

            HoldCleared(entity, thing);
        }

        private static bool WasRebuiltHere(Entity entity)
        {
            if (!Rebuilt.TryGetValue(entity, out float until))
            {
                return false;
            }

            if (UnityEngine.Time.realtimeSinceStartup < until)
            {
                return true;
            }

            Rebuilt.Remove(entity);
            return false;
        }

        /// <summary>
        ///     The event here that stands for the host's: one known already, the one the city was sent with, or a new
        ///     one, so that this player's event journal lists it as well.
        /// </summary>
        private Entity EventOf(HazardData thing, Entity target)
        {
            if (thing.Event == 0 || string.IsNullOrEmpty(thing.EventPrefab))
            {
                return Entity.Null;
            }

            if (_events.TryGetValue(thing.Event, out Entity known))
            {
                // over already here: not a second time
                return Live(known) ? known : Entity.Null;
            }

            Entity prefab = PrefabLookup.Find(EntityManager, _prefabSystem, thing.EventPrefab);
            if (prefab == Entity.Null || !EntityManager.HasComponent<EventData>(prefab))
            {
                return Entity.Null;
            }

            Entity cause = CauseOf(target);
            if (Live(cause) && EntityManager.HasComponent<PrefabRef>(cause) &&
                EntityManager.GetComponentData<PrefabRef>(cause).m_Prefab == prefab)
            {
                _events[thing.Event] = cause;
                return cause;
            }

            // storms and waves come from DisasterSyncSystem; other events need more than a building to start
            if (EntityManager.HasComponent<WeatherPhenomenonData>(prefab) || EntityManager.HasComponent<WaterLevelChangeData>(prefab) ||
                (!EntityManager.HasComponent<FireEvent>(prefab) && !EntityManager.HasComponent<DestructionData>(prefab)))
            {
                return Entity.Null;
            }

            cause = Create(EntityManager, EntityManager.GetComponentData<EventData>(prefab).m_Archetype);
            EntityManager.SetComponentData(cause, new PrefabRef(prefab));
            if (EntityManager.HasBuffer<TargetElement>(cause))
            {
                EntityManager.GetBuffer<TargetElement>(cause).Add(new TargetElement(target));
            }

            _events[thing.Event] = cause;
            return cause;
        }

        private void Extinguish(Entity entity)
        {
            if (!EntityManager.HasComponent<OnFire>(entity))
            {
                return;
            }

            EntityManager.RemoveComponent<OnFire>(entity);
            EntityManager.AddComponent<BatchesUpdated>(entity);
            SetEfficiency(entity, 1f);
            if (EntityManager.HasBuffer<InstalledUpgrade>(entity))
            {
                using (NativeArray<InstalledUpgrade> upgrades =
                       EntityManager.GetBuffer<InstalledUpgrade>(entity, true).ToNativeArray(Allocator.Temp))
                {
                    foreach (InstalledUpgrade upgrade in upgrades)
                    {
                        if (Live(upgrade.m_Upgrade) && !EntityManager.HasComponent<Building>(upgrade.m_Upgrade))
                        {
                            EntityManager.AddComponent<BatchesUpdated>(upgrade.m_Upgrade);
                        }
                    }
                }
            }
        }

        private void SetEfficiency(Entity entity, float efficiency)
        {
            if (EntityManager.HasBuffer<Efficiency>(entity))
            {
                BuildingUtils.SetEfficiencyFactor(EntityManager.GetBuffer<Efficiency>(entity), EfficiencyFactor.Fire, efficiency);
            }
        }

        private void SetDamage(Entity entity, float[] values)
        {
            float3 damage = NetRefs.V3(values);
            bool damaged = EntityManager.HasComponent<Damaged>(entity);
            if (math.all(damage <= 0f))
            {
                if (damaged)
                {
                    EntityManager.RemoveComponent<Damaged>(entity);
                    EntityManager.AddComponent<BatchesUpdated>(entity);
                }
            }
            else if (damaged)
            {
                EntityManager.SetComponentData(entity, new Damaged(damage));
            }
            else
            {
                EntityManager.AddComponentData(entity, new Damaged(damage));
                EntityManager.AddComponent<BatchesUpdated>(entity);
            }
        }

        /// <summary>
        ///     The ruin collapses here on its own; from then on it is cleared as far as the host's.
        /// </summary>
        private void HoldCleared(Entity entity, HazardData thing)
        {
            if (!thing.Destroyed || thing.Cleared < 0f || !EntityManager.HasComponent<Destroyed>(entity))
            {
                return;
            }

            Destroyed destroyed = EntityManager.GetComponentData<Destroyed>(entity);
            if (destroyed.m_Cleared >= 0f && destroyed.m_Cleared != thing.Cleared)
            {
                destroyed.m_Cleared = thing.Cleared;
                EntityManager.SetComponentData(entity, destroyed);
            }
        }

        private void Hold()
        {
            if (_held.Count == 0)
            {
                return;
            }

            List<Entity> removed = null;
            foreach (KeyValuePair<Entity, Held> held in _held)
            {
                Entity entity = held.Key;
                HazardData thing = held.Value.Data;
                if (!Live(entity))
                {
                    (removed ??= new List<Entity>()).Add(entity);
                    continue;
                }

                HoldCleared(entity, thing);
                if (thing.Fire < 0f || !EntityManager.HasComponent<OnFire>(entity))
                {
                    continue;
                }

                OnFire fire = EntityManager.GetComponentData<OnFire>(entity);
                if (fire.m_Intensity != thing.Fire)
                {
                    fire.m_Intensity = thing.Fire;
                    EntityManager.SetComponentData(entity, fire);
                }

                SetEfficiency(entity, thing.Fire > 0.01f ? 0f : 1f);
                if (thing.Damage != null && EntityManager.HasComponent<Damaged>(entity))
                {
                    // the water of the fire engines here would do damage of its own
                    EntityManager.SetComponentData(entity, new Damaged(NetRefs.V3(thing.Damage)));
                }

                if (thing.Reported)
                {
                    CallFireEngine(entity, fire, held.Value);
                }
            }

            foreach (Entity entity in removed ?? new List<Entity>())
            {
                _held.Remove(entity);
                BurningHere.Remove(entity);
                DestroyedHere.Remove(entity);
            }
        }

        // as FireSimulationSystem does on the host
        private void CallFireEngine(Entity entity, OnFire fire, Held held)
        {
            uint frame = _simulationSystem.frameIndex;
            if ((held.LastRequest != 0 && frame - held.LastRequest < RequestInterval) ||
                (EntityManager.Exists(fire.m_RescueRequest) && EntityManager.HasComponent<FireRescueRequest>(fire.m_RescueRequest)))
            {
                return;
            }

            held.LastRequest = math.max(1u, frame);
            Entity request = Create(EntityManager, _rescueRequest);
            EntityManager.SetComponentData(request, new FireRescueRequest(entity, fire.m_Intensity, FireRescueRequestType.Fire));
            EntityManager.SetComponentData(request, new RequestGroup(4u));
        }

        // ---------- rebuilding (both sides) ----------

        private void Rebuild(RebuildCommand command)
        {
            foreach (NetRef target in command.Buildings)
            {
                if (NetRefs.ResolveBuilding(EntityManager, target, out Entity building, _prefabSystem) &&
                    EntityManager.HasComponent<Building>(building) && EntityManager.HasComponent<Destroyed>(building))
                {
                    if (Command.CurrentRole == MultiplayerRole.Client)
                    {
                        MarkRebuilt(building);
                    }

                    _held.Remove(building);
                    Restore(EntityManager, building, _buildingConfiguration);
                    BaseGameLog.Info($"Rebuilt by another player: {target.Prefab}");
                }
            }
        }

        /// <summary>
        ///     Makes a ruin whole again, as the Rebuild button does. The game brings back the parts of the building
        ///     and its water, power and garbage service when it sees it updated.
        /// </summary>
        private static void Restore(EntityManager em, Entity entity, EntityQuery buildingConfiguration)
        {
            if (em.HasBuffer<Game.Areas.SubArea>(entity) && !buildingConfiguration.IsEmptyIgnoreFilter)
            {
                Entity rubble = buildingConfiguration.GetSingleton<BuildingConfigurationData>().m_CollapsedSurface;
                using (NativeArray<Game.Areas.SubArea> areas = em.GetBuffer<Game.Areas.SubArea>(entity, true).ToNativeArray(Allocator.Temp))
                {
                    foreach (Game.Areas.SubArea area in areas)
                    {
                        if (em.Exists(area.m_Area) && em.HasComponent<PrefabRef>(area.m_Area) &&
                            IsRubble(em, em.GetComponentData<PrefabRef>(area.m_Area).m_Prefab, rubble))
                        {
                            em.AddComponent<Deleted>(area.m_Area);
                        }
                    }
                }
            }

            em.RemoveComponent<Destroyed>(entity);
            em.RemoveComponent<Damaged>(entity);
            em.RemoveComponent<RescueTarget>(entity);
            em.RemoveComponent<Game.Rendering.InterpolatedTransform>(entity);
            em.AddComponent<Updated>(entity);
        }

        private static bool IsRubble(EntityManager em, Entity prefab, Entity rubble)
        {
            if (prefab == rubble)
            {
                return true;
            }

            if (rubble == Entity.Null || !em.HasBuffer<PlaceholderObjectElement>(rubble))
            {
                return false;
            }

            DynamicBuffer<PlaceholderObjectElement> choices = em.GetBuffer<PlaceholderObjectElement>(rubble, true);
            for (int i = 0; i < choices.Length; i++)
            {
                if (choices[i].m_Object == prefab)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    ///     Runs in the ApplyTool phase before the game's apply systems and sends the destroyed buildings the player
    ///     is rebuilding. The cost is charged by ChargeCaptureSystem, as for everything else.
    /// </summary>
    public partial class RebuildCaptureSystem : GameSystemBase
    {
        private EntityQuery _temps;
        private ToolSystem _toolSystem;
        private PrefabSystem _prefabSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            _toolSystem = World.GetOrCreateSystemManaged<ToolSystem>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _temps = GetEntityQuery(ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Building>(), ComponentType.Exclude<Destroyed>());
            RequireForUpdate(_temps);
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole == MultiplayerRole.None || Command.SendToAll == null ||
                !(PlaceCaptureSystem.ApplyingTool(_toolSystem) is UpgradeToolSystem))
            {
                return;
            }

            var buildings = new List<NetRef>();
            using (NativeArray<Temp> temps = _temps.ToComponentDataArray<Temp>(Allocator.Temp))
            {
                foreach (Temp temp in temps)
                {
                    if ((temp.m_Flags & TempFlags.Upgrade) == 0 || (temp.m_Flags & (TempFlags.Cancel | TempFlags.Delete)) != 0 ||
                        temp.m_Original == Entity.Null || !EntityManager.Exists(temp.m_Original) ||
                        !EntityManager.HasComponent<Destroyed>(temp.m_Original))
                    {
                        continue;
                    }

                    NetRef building = NetRefs.Describe(EntityManager, temp.m_Original, _prefabSystem);
                    if (building.Kind == 3 && building.Prefab != null)
                    {
                        if (Command.CurrentRole == MultiplayerRole.Client)
                        {
                            HazardSyncSystem.MarkRebuilt(temp.m_Original);
                        }

                        buildings.Add(building);
                    }
                }
            }

            if (buildings.Count > 0)
            {
                Command.SendToAll(new RebuildCommand { Buildings = buildings.ToArray() });
                BaseGameLog.Info($"Rebuild sent: {buildings.Count} building(s)");
            }
        }
    }
}
