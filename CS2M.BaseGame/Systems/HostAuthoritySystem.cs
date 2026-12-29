using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     The host decides what the city's simulation does to buildings and money; joiners copy it.
    ///     On joiners the systems that grow, level up, abandon, burn or clear buildings by chance are switched off.
    /// </summary>
    public partial class HostAuthoritySystem : GameSystemBase
    {
        public static readonly InboundQueue<CommandBase> Pending = new InboundQueue<CommandBase>("HostAuthoritySystem", 8192, 256);

        private const float MoneyInterval = 1f;
        private const int WatchFrames = 30;

        /// <summary>
        ///     The most one ChargeCommand may take. One tool action costs far less (the dearest buildings cost
        ///     a few million); a larger value is a bad or hostile command.
        /// </summary>
        private const long MaxCharge = 50000000;

        // a building the host sent something about can still be on its way into the city
        private const float WaitForBuilding = 10f;

        private GameSystemBase[] _hostDecides;
        private CitySystem _citySystem;
        private PrefabSystem _prefabSystem;

        private bool _disabledHere;
        private float _lastMoneySend;
        private int _frame;

        private EntityQuery _levelUps;
        private EntityQuery _abandoned;
        private readonly HashSet<Entity> _sentLevelUps = new HashSet<Entity>();
        private readonly HashSet<Entity> _sentAbandoned = new HashSet<Entity>();
        private readonly HashSet<Entity> _sentConstruction = new HashSet<Entity>();
        private readonly List<KeyValuePair<float, LevelUpCommand>> _waiting = new List<KeyValuePair<float, LevelUpCommand>>();

        // host: what each joiner has been charged so far this session, net of refunds. A refund (a negative
        // charge, e.g. bulldozing something just built) is only given back out of that, so a joiner can never
        // add money to the city by sending negative charges.
        private readonly Dictionary<int, long> _charged = new Dictionary<int, long>();

        protected override void OnCreate()
        {
            base.OnCreate();
            _hostDecides = new GameSystemBase[]
            {
                World.GetOrCreateSystemManaged<ZoneSpawnSystem>(),
                World.GetOrCreateSystemManaged<BuildingUpkeepSystem>(),
                World.GetOrCreateSystemManaged<CondemnedBuildingSystem>(),
                World.GetOrCreateSystemManaged<DestroyAbandonedSystem>(),
                World.GetOrCreateSystemManaged<FireHazardSystem>()
            };
            _citySystem = World.GetOrCreateSystemManaged<CitySystem>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _levelUps = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderConstruction>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
            _abandoned = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Abandoned>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() }
            });
        }

        protected override void OnUpdate()
        {
            MultiplayerRole role = Command.CurrentRole;
            SetSimulationDecisions(role != MultiplayerRole.Client);
            if (role == MultiplayerRole.None)
            {
                _sentLevelUps.Clear();
                _sentAbandoned.Clear();
                _sentConstruction.Clear();
                _waiting.Clear();
                _charged.Clear();
                return;
            }

            if (role == MultiplayerRole.Server)
            {
                SendMoney();
                if (++_frame % WatchFrames == 0)
                {
                    WatchBuildings();
                }
            }

            RetryWaiting();
            while (Pending.TryDequeue(out CommandBase command))
            {
                try
                {
                    // the handlers already refuse these from the wrong side; the role checks here are a second layer
                    switch (command)
                    {
                        case GrowCommand grow when role == MultiplayerRole.Client:
                            ApplyGrow(grow);
                            break;
                        case GrownRemovedCommand removed when role == MultiplayerRole.Client:
                            ApplyRemoved(removed);
                            break;
                        case LevelUpCommand levelUp when role == MultiplayerRole.Client:
                            if (!ApplyLevelUp(levelUp))
                            {
                                _waiting.Add(new KeyValuePair<float, LevelUpCommand>(
                                    UnityEngine.Time.realtimeSinceStartup + WaitForBuilding, levelUp));
                            }

                            break;
                        case AbandonCommand abandon when role == MultiplayerRole.Client:
                            ApplyAbandon(abandon);
                            break;
                        case MoneyCommand money when role == MultiplayerRole.Client:
                            SetMoney(money.Money);
                            break;
                        case ChargeCommand charge when role == MultiplayerRole.Server:
                            ApplyCharge(charge);
                            break;
                    }
                }
                catch (System.Exception e)
                {
                    Inbound.Failed(nameof(HostAuthoritySystem), e);
                }
            }
        }

        private void SetSimulationDecisions(bool enabled)
        {
            if (!enabled && !_disabledHere)
            {
                foreach (GameSystemBase system in _hostDecides)
                {
                    system.Enabled = false;
                }

                _disabledHere = true;
                BaseGameLog.Info("Joined as a client: what happens to buildings now comes from the host");
            }
            else if (enabled && _disabledHere)
            {
                foreach (GameSystemBase system in _hostDecides)
                {
                    system.Enabled = true;
                }

                _disabledHere = false;
            }
        }

        // ---------- money ----------

        private int GetMoney()
        {
            Entity city = _citySystem.City;
            return city != Entity.Null && EntityManager.HasComponent<PlayerMoney>(city)
                ? EntityManager.GetComponentData<PlayerMoney>(city).money
                : 0;
        }

        private void ApplyCharge(ChargeCommand charge)
        {
            long amount = charge.Amount;
            if (amount > MaxCharge)
            {
                Inbound.Warn("charge-max", $"Charge of {amount} from player {charge.SenderId} is over the limit; {MaxCharge} charged");
                amount = MaxCharge;
            }

            _charged.TryGetValue(charge.SenderId, out long paid);
            if (amount < 0)
            {
                long refund = System.Math.Min(-amount, System.Math.Max(0L, paid));
                if (refund < -amount)
                {
                    Inbound.Warn("charge-refund",
                        $"Refund of {-amount} from player {charge.SenderId} is more than they have paid; {refund} refunded");
                }

                amount = -refund;
            }

            if (amount == 0)
            {
                return;
            }

            _charged[charge.SenderId] = paid + amount;
            SetMoney(ClampInt((long)GetMoney() - amount));
        }

        /// <summary>
        ///     Host: gives back what the host's own action cost (or takes back what it brought in).
        /// </summary>
        internal void Refund(long amount)
        {
            Entity city = _citySystem.City;
            if (city != Entity.Null && EntityManager.HasComponent<PlayerMoney>(city) &&
                !EntityManager.GetComponentData<PlayerMoney>(city).m_Unlimited)
            {
                SetMoney(ClampInt(GetMoney() + amount));
            }
        }

        private static int ClampInt(long value) =>
            (int)System.Math.Max(int.MinValue, System.Math.Min(int.MaxValue, value));

        private void SetMoney(int amount)
        {
            Entity city = _citySystem.City;
            if (city == Entity.Null || !EntityManager.HasComponent<PlayerMoney>(city))
            {
                return;
            }

            PlayerMoney money = EntityManager.GetComponentData<PlayerMoney>(city);
            // PlayerMoney keeps within +-2e9 but adds in int; step towards the target so nothing overflows
            const long limit = 2000000000;
            long target = System.Math.Max(-limit, System.Math.Min(limit, (long)amount));
            long difference = target - money.money;
            while (difference != 0)
            {
                int step = (int)System.Math.Max(-limit, System.Math.Min(limit, difference));
                money.Add(step);
                difference -= step;
            }

            EntityManager.SetComponentData(city, money);
        }

        private void SendMoney()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _lastMoneySend < MoneyInterval)
            {
                return;
            }

            _lastMoneySend = now;
            Command.SendToAll?.Invoke(new MoneyCommand { Money = GetMoney() });
            Entity city = _citySystem.City;
            if (city != Entity.Null && EntityManager.HasComponent<Population>(city))
            {
                Population population = EntityManager.GetComponentData<Population>(city);
                Command.SendToAll?.Invoke(new PopulationCommand
                {
                    Population = population.m_Population,
                    PopulationWithMoveIn = population.m_PopulationWithMoveIn,
                    AverageHappiness = population.m_AverageHappiness,
                    AverageHealth = population.m_AverageHealth,
                    Demand = DemandBars.Read(World)
                });
            }
        }

        // ---------- level-ups and abandonment (host) ----------

        private void WatchBuildings()
        {
            using (NativeArray<Entity> entities = _levelUps.ToEntityArray(Allocator.Temp))
            {
                var current = new HashSet<Entity>();
                foreach (Entity entity in entities)
                {
                    UnderConstruction construction = EntityManager.GetComponentData<UnderConstruction>(entity);
                    if (construction.m_NewPrefab == Entity.Null)
                    {
                        // a new building: its speed is random, so the joiners need the host's
                        if (construction.m_Speed != 0 && _sentConstruction.Add(entity))
                        {
                            NetRef started = NetRefs.Describe(EntityManager, entity, _prefabSystem);
                            if (started.Kind == 3)
                            {
                                Command.SendToAll?.Invoke(new LevelUpCommand
                                {
                                    Building = started, Progress = construction.m_Progress, Speed = construction.m_Speed
                                });
                            }
                        }

                        continue;
                    }

                    current.Add(entity);
                    if (_sentLevelUps.Contains(entity))
                    {
                        continue;
                    }

                    NetRef building = NetRefs.Describe(EntityManager, entity, _prefabSystem);
                    string newPrefab = PrefabLookup.Name(_prefabSystem, construction.m_NewPrefab);
                    if (building.Kind == 3 && newPrefab != null)
                    {
                        Command.SendToAll?.Invoke(new LevelUpCommand
                        {
                            Building = building, NewPrefab = newPrefab,
                            Progress = construction.m_Progress, Speed = construction.m_Speed
                        });
                        BaseGameLog.Info($"Level-up sent: {building.Prefab} -> {newPrefab}");
                    }

                    _sentLevelUps.Add(entity);
                }

                _sentLevelUps.IntersectWith(current);
                _sentConstruction.IntersectWith(entities.ToArray());
            }

            using (NativeArray<Entity> entities = _abandoned.ToEntityArray(Allocator.Temp))
            {
                var current = new HashSet<Entity>(entities.ToArray());
                foreach (Entity entity in entities)
                {
                    if (_sentAbandoned.Contains(entity))
                    {
                        continue;
                    }

                    NetRef building = NetRefs.Describe(EntityManager, entity, _prefabSystem);
                    if (building.Kind == 3)
                    {
                        Command.SendToAll?.Invoke(new AbandonCommand
                        {
                            Building = building,
                            AbandonmentTime = EntityManager.GetComponentData<Abandoned>(entity).m_AbandonmentTime
                        });
                    }

                    _sentAbandoned.Add(entity);
                }

                _sentAbandoned.IntersectWith(current);
            }
        }

        // ---------- applying the host's decisions (joiners) ----------

        /// <summary>
        ///     Queues the building and its parts together: the game connects them only when it builds them in one go.
        /// </summary>
        private void ApplyGrow(GrowCommand grow)
        {
            var buffer = new EntityCommandBuffer(Allocator.Temp);
            try
            {
                if (!Definitions.Create(EntityManager, _prefabSystem, buffer, grow.Definitions[0]))
                {
                    return;
                }

                for (int i = 1; i < grow.Definitions.Length; i++)
                {
                    // its paths only touch the neighbours' where the game itself would connect them
                    Definitions.Create(EntityManager, _prefabSystem, buffer, grow.Definitions[i], joinExisting: false);
                }

                buffer.Playback(EntityManager);
            }
            finally
            {
                buffer.Dispose();
            }
        }

        private void ApplyRemoved(GrownRemovedCommand removed)
        {
            foreach (NetRef target in removed.Buildings)
            {
                // often gone already, when a player bulldozed it
                if (NetRefs.ResolveBuilding(EntityManager, target, out Entity building, _prefabSystem) &&
                    EntityManager.HasComponent<Building>(building))
                {
                    EntityManager.AddComponent<Deleted>(building);
                }
            }
        }

        private void RetryWaiting()
        {
            for (int i = _waiting.Count - 1; i >= 0; i--)
            {
                bool applied = ApplyLevelUp(_waiting[i].Value);
                if (!applied && UnityEngine.Time.realtimeSinceStartup < _waiting[i].Key)
                {
                    continue;
                }

                if (!applied)
                {
                    Inbound.Warn("levelup-missing",
                        $"Construction or level-up for a building that isn't here ({_waiting[i].Value.Building.Prefab})");
                }

                _waiting.RemoveAt(i);
            }
        }

        /// <summary>
        ///     False when the building isn't here (yet).
        /// </summary>
        private bool ApplyLevelUp(LevelUpCommand levelUp)
        {
            if (!NetRefs.ResolveBuilding(EntityManager, levelUp.Building, out Entity building, _prefabSystem) ||
                !EntityManager.HasComponent<Building>(building))
            {
                return false;
            }

            Entity newPrefab = Entity.Null;
            if (!string.IsNullOrEmpty(levelUp.NewPrefab))
            {
                newPrefab = PrefabLookup.Find(EntityManager, _prefabSystem, levelUp.NewPrefab);
                if (newPrefab == Entity.Null || !EntityManager.HasComponent<BuildingData>(newPrefab))
                {
                    Inbound.Warn("levelup-prefab", $"Level-up received with an unknown prefab {levelUp.NewPrefab}");
                    return true;
                }
            }

            var construction = new UnderConstruction
            {
                m_NewPrefab = newPrefab, m_Progress = levelUp.Progress, m_Speed = levelUp.Speed
            };
            if (EntityManager.HasComponent<UnderConstruction>(building))
            {
                EntityManager.SetComponentData(building, construction);
            }
            else if (newPrefab != Entity.Null)
            {
                EntityManager.AddComponentData(building, construction);
            }

            return true;
        }

        private void ApplyAbandon(AbandonCommand abandon)
        {
            if (!NetRefs.ResolveBuilding(EntityManager, abandon.Building, out Entity building, _prefabSystem) ||
                !EntityManager.HasComponent<Building>(building) ||
                EntityManager.HasComponent<Abandoned>(building))
            {
                return;
            }

            EntityManager.AddComponentData(building, new Abandoned { m_AbandonmentTime = abandon.AbandonmentTime });
            if (!EntityManager.HasComponent<Updated>(building))
            {
                EntityManager.AddComponent<Updated>(building);
            }
        }
    }
}
