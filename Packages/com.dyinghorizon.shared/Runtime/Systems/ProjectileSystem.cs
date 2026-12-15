#if !DH_WEBGL_THIN_CLIENT
using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Shared.Systems
{
    public sealed class ProjectileSystem : IEcsSystem
    {
        public const float KnockbackDistance = 0.18f;
        public const float MutantRespawnSeconds = 12.0f;
        public const float PlayerRespawnSeconds = 5.0f;

        private readonly WorldCollision _collision;
        private readonly bool _pvpEnabled;
        private readonly List<int> _queryBuffer = new List<int>(64);
        private readonly List<int> _projectileIdsBuffer = new List<int>(128);

        public ProjectileSystem(WorldCollision collision, bool pvpEnabled = false)
        {
            _collision = collision ?? throw new ArgumentNullException(nameof(collision));
            _pvpEnabled = pvpEnabled;
        }

        public bool PvpEnabled => _pvpEnabled;

        public void Update(EcsWorld world, float dt)
        {
            ComponentStore<ProjectileData> projectiles = world.GetStore<ProjectileData>();
            _projectileIdsBuffer.Clear();
            ReadOnlySpan<int> denseIds = projectiles.DenseEntityIds;
            for (int i = 0; i < denseIds.Length; i++)
            {
                _projectileIdsBuffer.Add(denseIds[i]);
            }

            for (int i = 0; i < _projectileIdsBuffer.Count; i++)
            {
                Entity projEntity = world.GetEntityById(_projectileIdsBuffer[i]);
                if (!world.IsAlive(projEntity) ||
                    !world.Has<ProjectileData>(projEntity) ||
                    !world.Has<Transform2D>(projEntity) ||
                    !world.Has<Velocity2D>(projEntity))
                {
                    continue;
                }

                ref ProjectileData proj = ref world.Get<ProjectileData>(projEntity);
                proj.RemainingLife -= dt;
                if (proj.RemainingLife <= 0f)
                {
                    world.DestroyDeferred(projEntity);
                    continue;
                }

                ref Transform2D transform = ref world.Get<Transform2D>(projEntity);
                Velocity2D velocity = world.Get<Velocity2D>(projEntity);
                float projRadius = world.TryGet(projEntity, out Collider2DData col) && col.Radius > 0f
                    ? col.Radius
                    : WeaponCombatSystem.ProjectileColliderRadius;

                Vec2 stepTotal = velocity.Value * dt;
                float moveDist = stepTotal.Magnitude;
                Vec2 moveDir = moveDist > 1e-6f ? (stepTotal / moveDist) : Vec2.FromAngle(transform.RotationRad);

                int substeps = System.Math.Max(1, (int)MathF.Ceiling(moveDist / 0.35f));
                Vec2 subDelta = stepTotal / substeps;
                Vec2 pos = transform.Position;
                bool destroyed = false;

                for (int s = 0; s < substeps && !destroyed; s++)
                {
                    pos = pos + subDelta;

                    if (_collision.OverlapsSolid(pos, projRadius))
                    {
                        destroyed = true;
                        break;
                    }

                    world.SpatialGrid.QueryRadius(pos, projRadius + 0.85f, _queryBuffer);
                    for (int q = 0; q < _queryBuffer.Count; q++)
                    {
                        int candidateId = _queryBuffer[q];
                        if (candidateId == projEntity.Id)
                        {
                            continue;
                        }

                        Entity target = world.GetEntityById(candidateId);
                        if (!world.IsAlive(target) || !world.Has<Transform2D>(target))
                        {
                            continue;
                        }

                        uint targetNetId = world.TryGet(target, out NetworkIdentity tNet) ? tNet.NetId : 0u;
                        if (targetNetId != 0u && targetNetId == proj.OwnerNetId)
                        {
                            continue;
                        }

                        float targetRadius = world.TryGet(target, out Collider2DData tCol) && tCol.Radius > 0f
                            ? tCol.Radius
                            : 0.45f;

                        ref Transform2D targetTransform = ref world.Get<Transform2D>(target);
                        float hitRadius = projRadius + targetRadius;
                        if (Vec2.DistanceSquared(pos, targetTransform.Position) > (hitRadius * hitRadius))
                        {
                            continue;
                        }

                        if (world.Has<MutantAI>(target) && world.Has<HealthData>(target))
                        {
                            ref MutantAI mutant = ref world.Get<MutantAI>(target);
                            if (mutant.IsDead)
                            {
                                continue;
                            }

                            ref HealthData health = ref world.Get<HealthData>(target);
                            health.Current -= proj.Damage;
                            health.HitFlashTimer = 0.12f;

                            Vec2 knockedPos = targetTransform.Position + (moveDir * KnockbackDistance);
                            targetTransform.Position = _collision.ResolveCircleMovement(targetTransform.Position, knockedPos, targetRadius);

                            world.FrameEvents.Add(new CombatEvent
                            {
                                Type = CombatEventType.HitConfirm,
                                SourceNetId = proj.OwnerNetId,
                                TargetNetId = targetNetId,
                                Position = targetTransform.Position,
                                Direction = moveDir,
                                SubType = proj.WeaponSlot,
                                Value = (short)MathF.Round(proj.Damage)
                            });

                            if (health.Current <= 0f)
                            {
                                health.Current = 0f;
                                mutant.IsDead = true;
                                mutant.RespawnTimer = MutantRespawnSeconds;
                                if (world.Has<Velocity2D>(target))
                                {
                                    world.Get<Velocity2D>(target).Value = Vec2.Zero;
                                }

                                AwardKillToOwner(world, proj.OwnerNetId);

                                world.FrameEvents.Add(new CombatEvent
                                {
                                    Type = CombatEventType.EntityDied,
                                    SourceNetId = proj.OwnerNetId,
                                    TargetNetId = targetNetId,
                                    Position = targetTransform.Position,
                                    Direction = moveDir,
                                    SubType = (byte)EntityKind.Mutant,
                                    Value = (short)mutant.Kind
                                });
                            }

                            destroyed = true;
                            break;
                        }

                        if (_pvpEnabled && world.Has<PlayerTag>(target) && world.Has<SurvivorVitals>(target))
                        {
                            ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(target);
                            if (!vitals.IsAlive)
                            {
                                continue;
                            }

                            vitals.Health = MathF.Max(0f, vitals.Health - proj.Damage);
                            vitals.HitFlashTimer = 0.12f;

                            Vec2 knockedPos = targetTransform.Position + (moveDir * KnockbackDistance);
                            targetTransform.Position = _collision.ResolveCircleMovement(targetTransform.Position, knockedPos, targetRadius);

                            world.FrameEvents.Add(new CombatEvent
                            {
                                Type = CombatEventType.HitConfirm,
                                SourceNetId = proj.OwnerNetId,
                                TargetNetId = targetNetId,
                                Position = targetTransform.Position,
                                Direction = moveDir,
                                SubType = proj.WeaponSlot,
                                Value = (short)MathF.Round(proj.Damage)
                            });

                            if (vitals.Health <= 0f)
                            {
                                vitals.RunState = SurvivorRunState.Dead;
                                vitals.RespawnTimer = PlayerRespawnSeconds;
                                AwardKillToOwner(world, proj.OwnerNetId);

                                world.FrameEvents.Add(new CombatEvent
                                {
                                    Type = CombatEventType.EntityDied,
                                    SourceNetId = proj.OwnerNetId,
                                    TargetNetId = targetNetId,
                                    Position = targetTransform.Position,
                                    Direction = moveDir,
                                    SubType = (byte)EntityKind.Player,
                                    Value = 0
                                });
                            }

                            destroyed = true;
                            break;
                        }
                    }
                }

                transform.Position = pos;
                if (destroyed)
                {
                    world.DestroyDeferred(projEntity);
                }
            }
        }

        private static void AwardKillToOwner(EcsWorld world, uint ownerNetId)
        {
            if (ownerNetId == 0u)
            {
                return;
            }

            if (world.TryGetByNetworkId(ownerNetId, out Entity owner) && world.Has<SurvivorInventory>(owner))
            {
                world.Get<SurvivorInventory>(owner).Kills++;
            }
        }
    }
}
#endif
