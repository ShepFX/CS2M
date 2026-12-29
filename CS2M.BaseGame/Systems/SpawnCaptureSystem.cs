using System.Collections.Generic;
using CS2M.API.Commands;
using CS2M.BaseGame.Commands;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace CS2M.BaseGame.Systems
{
    /// <summary>
    ///     Host only. Runs just before GenerateObjectsSystem and sends each growable building definition
    ///     the zone spawner made (permanent + construction, no owner, not replacing anything), together with the
    ///     definitions of its surfaces and paths, which point at it by prefab, position and rotation.
    /// </summary>
    public partial class SpawnCaptureSystem : GameSystemBase
    {
        private EntityQuery _definitions;
        private EntityQuery _parts;
        private PrefabSystem _prefabSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _definitions = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<ObjectDefinition>() },
                None = new[] { ComponentType.ReadOnly<OwnerDefinition>() }
            });
            _parts = GetEntityQuery(ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<OwnerDefinition>(),
                ComponentType.ReadOnly<Updated>());
            RequireForUpdate(_definitions);
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole != MultiplayerRole.Server || Command.SendToAll == null)
            {
                return;
            }

            using (NativeArray<Entity> entities = _definitions.ToEntityArray(Allocator.Temp))
            using (NativeArray<Entity> parts = _parts.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    CreationDefinition definition = EntityManager.GetComponentData<CreationDefinition>(entity);
                    const CreationFlags spawn = CreationFlags.Permanent | CreationFlags.Construction;
                    if ((definition.m_Flags & spawn) != spawn || definition.m_Original != Entity.Null)
                    {
                        continue;
                    }

                    DefinitionData building = Definitions.Describe(EntityManager, _prefabSystem, entity);
                    if (building.Prefab == null)
                    {
                        continue;
                    }

                    var definitions = new List<DefinitionData> { building };
                    ObjectDefinition o = EntityManager.GetComponentData<ObjectDefinition>(entity);
                    foreach (Entity part in parts)
                    {
                        OwnerDefinition owner = EntityManager.GetComponentData<OwnerDefinition>(part);
                        if (owner.m_Prefab == definition.m_Prefab && owner.m_Position.Equals(o.m_Position) &&
                            EntityManager.GetComponentData<CreationDefinition>(part).m_Original == Entity.Null)
                        {
                            definitions.Add(Definitions.Describe(EntityManager, _prefabSystem, part));
                        }
                    }

                    Command.SendToAll(new GrowCommand { Definitions = definitions.ToArray() });
                    BaseGameLog.Info($"Spawn sent: {building.Prefab} at {o.m_Position} with {definitions.Count - 1} part(s)");
                }
            }
        }
    }

    /// <summary>
    ///     Host only. Runs in ModificationEnd, where everything removed this frame still exists, and sends the grown
    ///     buildings among it. Those a player bulldozed are sent twice, which the joiners ignore.
    /// </summary>
    public partial class GrownRemovalSystem : GameSystemBase
    {
        private EntityQuery _removed;
        private PrefabSystem _prefabSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _removed = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Buildings.Building>(), ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
            });
            RequireForUpdate(_removed);
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole != MultiplayerRole.Server || Command.SendToAll == null)
            {
                return;
            }

            var buildings = new List<NetRef>();
            using (NativeArray<Entity> entities = _removed.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!NetRefs.IsGrown(EntityManager, EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab))
                    {
                        continue;
                    }

                    NetRef building = NetRefs.Describe(EntityManager, entity, _prefabSystem);
                    if (building.Kind == 3)
                    {
                        buildings.Add(building);
                    }
                }
            }

            if (buildings.Count > 0)
            {
                Command.SendToAll(new GrownRemovedCommand { Buildings = buildings.ToArray() });
                BaseGameLog.Info($"Grown buildings removed: {buildings.Count} sent");
            }
        }
    }

    /// <summary>
    ///     Joiners only. Runs before ToolApplySystem and adds up the costs the same way it does,
    ///     so the host can charge the city for this player's action.
    /// </summary>
    public partial class ChargeCaptureSystem : GameSystemBase
    {
        private EntityQuery _temps;

        protected override void OnCreate()
        {
            base.OnCreate();
            _temps = GetEntityQuery(ComponentType.ReadOnly<Temp>());
            RequireForUpdate(_temps);
        }

        protected override void OnUpdate()
        {
            if (Command.CurrentRole != MultiplayerRole.Client || Command.SendToServer == null)
            {
                return;
            }

            int total = Cost(EntityManager, _temps);
            if (total != 0)
            {
                Command.SendToServer(new ChargeCommand { Amount = total });
            }
        }

        /// <summary>
        ///     What the tool action being applied costs; negative when it gives money back.
        /// </summary>
        internal static int Cost(EntityManager em, EntityQuery temps)
        {
            int total = 0;
            using (NativeArray<Entity> entities = temps.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    Temp temp = em.GetComponentData<Temp>(entity);
                    // the host refuses what it doesn't have, so it mustn't pay for it either
                    if (temp.m_Cost != 0 && (temp.m_Flags & TempFlags.Cancel) == 0 && !MissingOnHost(em, entity))
                    {
                        total += temp.m_Cost;
                    }
                }
            }

            return total;
        }

        private static bool MissingOnHost(EntityManager em, Entity entity) =>
            em.HasComponent<PrefabRef>(entity) && HostContent.IsMissing(em.GetComponentData<PrefabRef>(entity).m_Prefab);
    }
}
