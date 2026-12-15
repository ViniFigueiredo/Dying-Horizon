#if !DH_WEBGL_THIN_CLIENT
using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Shared.Systems
{
    public sealed class MutantAISystem : IEcsSystem
    {
        public const float AttackRangeMargin = 0.15f;
        public const float AttackCooldownSeconds = 1.65f;
        public const float PatrolSpeedMultiplier = 0.55f;
        public const float RespawnOffsetDistance = 6.0f;
        public const float GunshotAlertRadius = 16.0f;
        public const float InvestigateDurationSeconds = 6.0f;
        public const float StealthDetectionMultiplier = 0.42f;

        private readonly WorldCollision _collision;
        private readonly List<int> _queryBuffer = new List<int>(64);
        private readonly List<Vec2> _gunshotPositions = new List<Vec2>(32);

        public MutantAISystem(WorldCollision collision)
        {
            _collision = collision ?? throw new ArgumentNullException(nameof(collision));
        }

        public void Update(EcsWorld world, float dt)
        {
            // Gunshots alert nearby mutants; melee swings stay silent.
            _gunshotPositions.Clear();
            List<CombatEvent> events = world.FrameEvents;
            for (int i = 0; i < events.Count; i++)
            {
                if (events[i].Type == CombatEventType.ShotFired)
                {
                    _gunshotPositions.Add(events[i].Position);
                }
            }

            float gunshotRadiusSq = GunshotAlertRadius * GunshotAlertRadius;

            ComponentStore<MutantAI> mutants = world.GetStore<MutantAI>();
            ReadOnlySpan<int> mutantIds = mutants.DenseEntityIds;

            for (int i = 0; i < mutantIds.Length; i++)
            {
                Entity mutantEntity = world.GetEntityById(mutantIds[i]);
                if (!world.IsAlive(mutantEntity) || !world.Has<Transform2D>(mutantEntity))
                {
                    continue;
                }

                ref MutantAI ai = ref world.Get<MutantAI>(mutantEntity);
                ref Transform2D transform = ref world.Get<Transform2D>(mutantEntity);

                if (world.Has<HealthData>(mutantEntity))
                {
                    ref HealthData hp = ref world.Get<HealthData>(mutantEntity);
                    if (hp.HitFlashTimer > 0f)
                    {
                        hp.HitFlashTimer = MathF.Max(0f, hp.HitFlashTimer - dt);
                    }
                }

                float radius = world.TryGet(mutantEntity, out Collider2DData col) && col.Radius > 0f
                    ? col.Radius
                    : 0.45f;

                if (ai.IsDead)
                {
                    ai.RespawnTimer -= dt;
                    if (ai.RespawnTimer <= 0f)
                    {
                        RespawnMutant(world, mutantEntity, ref ai, ref transform, radius);
                    }

                    continue;
                }

                if (ai.AttackCooldown > 0f)
                {
                    ai.AttackCooldown = MathF.Max(0f, ai.AttackCooldown - dt);
                }

                Entity targetPlayer = FindNearestAlivePlayer(world, transform.Position, ai.DetectionRadius, out Vec2 targetPos, out float targetRadius);
                Vec2 startPos = transform.Position;
                Vec2 moveDir = Vec2.Zero;
                float moveSpeed = 0f;
                bool pursuing = false;

                if (targetPlayer.IsValid)
                {
                    ai.HasInvestigateTarget = false;
                    ai.InvestigateTimer = 0f;
                    pursuing = true;

                    Vec2 toTarget = targetPos - startPos;
                    float dist = toTarget.Magnitude;
                    float attackRange = radius + targetRadius + AttackRangeMargin;

                    if (dist <= attackRange)
                    {
                        if (ai.AttackCooldown <= 0f)
                        {
                            PerformMeleeAttack(world, mutantEntity, targetPlayer, ref ai, targetPos, toTarget);
                        }
                    }
                    else
                    {
                        Vec2 desiredDir = dist > 1e-5f ? (toTarget / dist) : Vec2.Right;
                        moveDir = ComputeChaseDirection(startPos, desiredDir, radius, ref ai, dt);
                        moveSpeed = ai.MoveSpeed;
                    }
                }
                else
                {
                    if (_gunshotPositions.Count > 0)
                    {
                        float bestShotSq = gunshotRadiusSq;
                        bool heardShot = false;
                        Vec2 closestShot = Vec2.Zero;
                        for (int g = 0; g < _gunshotPositions.Count; g++)
                        {
                            float dSq = Vec2.DistanceSquared(startPos, _gunshotPositions[g]);
                            if (dSq <= bestShotSq)
                            {
                                bestShotSq = dSq;
                                closestShot = _gunshotPositions[g];
                                heardShot = true;
                            }
                        }

                        if (heardShot)
                        {
                            ai.InvestigatePos = closestShot;
                            ai.HasInvestigateTarget = true;
                            ai.InvestigateTimer = InvestigateDurationSeconds;
                        }
                    }

                    if (ai.HasInvestigateTarget)
                    {
                        ai.InvestigateTimer -= dt;
                        Vec2 toNoise = ai.InvestigatePos - startPos;
                        float distToNoise = toNoise.Magnitude;
                        if (ai.InvestigateTimer <= 0f || distToNoise <= 1.1f)
                        {
                            ai.HasInvestigateTarget = false;
                            ai.InvestigateTimer = 0f;
                            ai.PatrolWaitTimer = 0.6f;
                        }
                        else
                        {
                            pursuing = true;
                            Vec2 desiredDir = toNoise / distToNoise;
                            moveDir = ComputeChaseDirection(startPos, desiredDir, radius, ref ai, dt);
                            moveSpeed = ai.MoveSpeed;
                        }
                    }
                    else
                    {
                        if (ai.PatrolWaitTimer > 0f)
                        {
                            ai.PatrolWaitTimer -= dt;
                            if (ai.PatrolWaitTimer <= 0f)
                            {
                                ai.PatrolTarget = PickPatrolTarget(world, ai.OriginPos, radius);
                            }
                        }
                        else
                        {
                            Vec2 toPatrol = ai.PatrolTarget - startPos;
                            float distToPatrol = toPatrol.Magnitude;
                            if (distToPatrol <= 0.35f)
                            {
                                ai.PatrolWaitTimer = world.Rng.NextRange(0.8f, 2.2f);
                            }
                            else
                            {
                                Vec2 patrolDir = toPatrol / distToPatrol;
                                if (_collision.CircleCastSolid(startPos, patrolDir, radius, 0.9f, out _))
                                {
                                    ai.PatrolWaitTimer = world.Rng.NextRange(0.4f, 1.2f);
                                }
                                else
                                {
                                    moveDir = patrolDir;
                                    moveSpeed = ai.PatrolSpeed > 0f
                                        ? ai.PatrolSpeed
                                        : (ai.MoveSpeed * PatrolSpeedMultiplier);
                                }
                            }
                        }
                    }
                }

                Vec2 resolvedPos = startPos;
                if (moveSpeed > 0f && moveDir.SqrMagnitude > 1e-4f)
                {
                    Vec2 desiredPos = startPos + (moveDir * (moveSpeed * dt));
                    resolvedPos = _collision.ResolveCircleMovement(startPos, desiredPos, radius);

                    // Switch to tangent avoidance if stuck while chasing.
                    if (pursuing)
                    {
                        float movedSq = Vec2.DistanceSquared(resolvedPos, ai.LastPos);
                        if (movedSq < 0.0004f)
                        {
                            ai.StuckTimer += dt;
                            if (ai.StuckTimer >= 0.30f)
                            {
                                Vec2 tangent = moveDir.Perpendicular();
                                if (world.Rng.NextBool(0.5f)) tangent = -tangent;
                                ai.AvoidTangent = tangent.Normalized;
                                ai.AvoidTimer = 0.50f;
                                ai.StuckTimer = 0f;
                            }
                        }
                        else
                        {
                            ai.StuckTimer = 0f;
                        }
                    }
                }

                transform.Position = resolvedPos;
                ai.LastPos = resolvedPos;

                Vec2 actualVel = dt > 1e-6f ? (resolvedPos - startPos) / dt : Vec2.Zero;
                if (world.Has<Velocity2D>(mutantEntity))
                {
                    world.Get<Velocity2D>(mutantEntity).Value = actualVel;
                }

                if (world.Has<FacingState>(mutantEntity))
                {
                    ref FacingState facing = ref world.Get<FacingState>(mutantEntity);
                    bool moving = actualVel.SqrMagnitude > 0.01f;
                    facing.IsMoving = moving;
                    if (moving)
                    {
                        facing.AimDirection = actualVel.Normalized;
                        if (MathF.Abs(actualVel.X) > 0.05f)
                        {
                            facing.FlipX = actualVel.X < 0f;
                        }
                    }
                }
            }
        }

        private Entity FindNearestAlivePlayer(EcsWorld world, Vec2 center, float radius, out Vec2 bestPos, out float bestRadius)
        {
            world.SpatialGrid.QueryRadius(center, radius, _queryBuffer);

            Entity nearest = Entity.None;
            float bestDistSq = radius * radius;
            bestPos = Vec2.Zero;
            bestRadius = PlayerMovementSystem.DefaultPlayerRadius;

            for (int i = 0; i < _queryBuffer.Count; i++)
            {
                Entity candidate = world.GetEntityById(_queryBuffer[i]);
                if (!world.IsAlive(candidate) ||
                    !world.Has<PlayerTag>(candidate) ||
                    !world.Has<Transform2D>(candidate))
                {
                    continue;
                }

                float detectionRadius = radius;
                if (world.TryGet(candidate, out SurvivorVitals vitals))
                {
                    if (!vitals.IsAlive)
                    {
                        continue;
                    }

                    if (vitals.IsStealth)
                    {
                        detectionRadius = radius * StealthDetectionMultiplier;
                    }
                }

                Vec2 pos = world.Get<Transform2D>(candidate).Position;
                float distSq = Vec2.DistanceSquared(center, pos);
                if (distSq <= (detectionRadius * detectionRadius) && distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    nearest = candidate;
                    bestPos = pos;
                    bestRadius = world.TryGet(candidate, out Collider2DData col) && col.Radius > 0f
                        ? col.Radius
                        : PlayerMovementSystem.DefaultPlayerRadius;
                }
            }

            return nearest;
        }

        private Vec2 ComputeChaseDirection(Vec2 pos, Vec2 desiredDir, float radius, ref MutantAI ai, float dt)
        {
            bool directBlocked = _collision.CircleCastSolid(pos, desiredDir, radius, 1.35f, out Vec2 hitNormal);

            if (ai.AvoidTimer > 0f)
            {
                ai.AvoidTimer -= dt;
                if (!directBlocked && ai.AvoidTimer <= 0.15f)
                {
                    ai.AvoidTimer = 0f;
                    ai.AvoidTangent = Vec2.Zero;
                    return desiredDir;
                }

                if (ai.AvoidTangent.SqrMagnitude > 1e-4f)
                {
                    if (!_collision.CircleCastSolid(pos, ai.AvoidTangent, radius, 0.75f, out _))
                    {
                        if (directBlocked && ai.AvoidTimer <= 0.05f)
                        {
                            ai.AvoidTimer = 0.45f;
                        }

                        return ai.AvoidTangent;
                    }
                }
            }

            if (directBlocked)
            {
                Vec2 t1 = hitNormal.Perpendicular().Normalized;
                Vec2 t2 = -t1;

                bool t1Blocked = _collision.CircleCastSolid(pos, t1, radius, 1.0f, out _);
                bool t2Blocked = _collision.CircleCastSolid(pos, t2, radius, 1.0f, out _);

                Vec2 chosen;
                if (t1Blocked && !t2Blocked)
                {
                    chosen = t2;
                }
                else if (t2Blocked && !t1Blocked)
                {
                    chosen = t1;
                }
                else if (ai.AvoidTangent.SqrMagnitude > 1e-4f)
                {
                    chosen = Vec2.Dot(t1, ai.AvoidTangent) >= Vec2.Dot(t2, ai.AvoidTangent) ? t1 : t2;
                }
                else
                {
                    chosen = Vec2.Dot(t1, desiredDir) >= Vec2.Dot(t2, desiredDir) ? t1 : t2;
                }

                ai.AvoidTangent = chosen;
                ai.AvoidTimer = 0.55f;
                return chosen;
            }

            ai.AvoidTangent = Vec2.Zero;
            return desiredDir;
        }

        private static void PerformMeleeAttack(
            EcsWorld world,
            Entity mutantEntity,
            Entity playerEntity,
            ref MutantAI ai,
            Vec2 targetPos,
            Vec2 toTarget)
        {
            ai.AttackCooldown = MutantAI.GetAttackCooldown(ai.Kind);

            if (world.Has<SurvivorVitals>(playerEntity))
            {
                ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(playerEntity);
                vitals.Health = MathF.Max(0f, vitals.Health - ai.AttackDamage);
                if (ai.RadiationDamage > 0f)
                {
                    vitals.Radiation = MathF.Min(100f, vitals.Radiation + ai.RadiationDamage);
                    if (vitals.Radiation >= SurvivalVitalsSystem.IrradiatedThreshold)
                    {
                        vitals.StatusFlags |= SurvivorStatusFlags.Irradiated;
                    }
                }

                float bleedChance = ai.BleedChance > 0f ? ai.BleedChance : MutantAI.GetBleedChance(ai.Kind);
                if (bleedChance > 0f && world.Rng.NextBool(bleedChance))
                {
                    vitals.StatusFlags |= SurvivorStatusFlags.Bleeding;
                }

                vitals.HitFlashTimer = 0.12f;
            }

            uint mutantNetId = world.TryGet(mutantEntity, out NetworkIdentity mNet) ? mNet.NetId : 0u;
            uint playerNetId = world.TryGet(playerEntity, out NetworkIdentity pNet) ? pNet.NetId : 0u;

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.MutantAttack,
                SourceNetId = mutantNetId,
                TargetNetId = playerNetId,
                Position = targetPos,
                Direction = toTarget.Normalized,
                SubType = (byte)ai.Kind,
                Value = (short)MathF.Round(ai.AttackDamage)
            });
        }

        private Vec2 PickPatrolTarget(EcsWorld world, Vec2 originPos, float radius)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Vec2 offset = world.Rng.NextUnitCircle() * world.Rng.NextRange(1.5f, 4.5f);
                Vec2 candidate = originPos + offset;
                if (!_collision.OverlapsSolid(candidate, radius))
                {
                    return candidate;
                }
            }

            return originPos;
        }

        private void RespawnMutant(EcsWorld world, Entity mutantEntity, ref MutantAI ai, ref Transform2D transform, float radius)
        {
            Vec2 spawnPos = ai.OriginPos;
            float baseAngle = world.Rng.NextFloat() * (MathF.PI * 2f);
            for (int a = 0; a < 8; a++)
            {
                float angle = baseAngle + (a * (MathF.PI * 0.25f));
                Vec2 candidate = ai.OriginPos + (Vec2.FromAngle(angle) * RespawnOffsetDistance);
                if (!_collision.OverlapsSolid(candidate, radius))
                {
                    spawnPos = candidate;
                    break;
                }
            }

            transform.Position = spawnPos;
            ai.IsDead = false;
            ai.RespawnTimer = 0f;
            ai.AttackCooldown = 0f;
            ai.AvoidTimer = 0f;
            ai.StuckTimer = 0f;
            ai.HasInvestigateTarget = false;
            ai.InvestigateTimer = 0f;
            ai.PatrolWaitTimer = 0.5f;
            ai.PatrolTarget = spawnPos;
            ai.LastPos = spawnPos;

            if (world.Has<HealthData>(mutantEntity))
            {
                ref HealthData hp = ref world.Get<HealthData>(mutantEntity);
                hp.Current = hp.Max;
                hp.HitFlashTimer = 0f;
            }
        }
    }
}
#endif
