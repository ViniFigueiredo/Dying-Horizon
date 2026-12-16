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
        public const float RespawnFarOffsetDistance = 12.0f;
        public const float GunshotAlertRadius = 16.0f;
        public const float InvestigateDurationSeconds = 6.0f;

        // Stealth visibility tuning (when the player holds Shift).
        public const float StealthDetectionMultiplier = 0.35f;
        public const float CoverStealthMultiplier = 0.45f;
        public const float StealthTouchDetectRadius = 0.95f;

        // Kill-milestone breather cooldown: every 5 kills pauses respawns in the area.
        public const int KillsPerBreatherStep = 5;
        public const float BreatherZoneRadius = 24.0f;
        public const float KillStreakResetSeconds = 90.0f;

        private struct SpawnBreatherZone
        {
            public Vec2 Center;
            public float RemainingSeconds;
        }

        private readonly WorldCollision _collision;
        private readonly List<int> _queryBuffer = new List<int>(64);
        private readonly List<Vec2> _gunshotPositions = new List<Vec2>(32);
        private readonly List<SpawnBreatherZone> _breatherZones = new List<SpawnBreatherZone>(16);

        private int _recentKillCount;
        private float _killStreakResetTimer;

        public MutantAISystem(WorldCollision collision)
        {
            _collision = collision ?? throw new ArgumentNullException(nameof(collision));
        }

        public int RecentKillCount => _recentKillCount;
        public int ActiveBreatherZoneCount => _breatherZones.Count;

        // Scales the area respawn pause as the player clears 5, 10, 15, or 20+ mobs.
        public static float GetBreatherCooldownSeconds(int killCount)
        {
            if (killCount < KillsPerBreatherStep)
            {
                return 0f;
            }

            int tier = killCount / KillsPerBreatherStep;
            return MathF.Min(70.0f, 10.0f + (tier * 15.0f));
        }

        public void Update(EcsWorld world, float dt)
        {
            UpdateBreatherTimers(dt);
            CollectFrameGunshotsAndKills(world);

            ComponentStore<MutantAI> mutants = world.GetStore<MutantAI>();
            ReadOnlySpan<int> mutantIds = mutants.DenseEntityIds;

            for (int i = 0; i < mutantIds.Length; i++)
            {
                Entity mutantEntity = world.GetEntityById(mutantIds[i]);
                if (!world.IsAlive(mutantEntity) || !world.Has<Transform2D>(mutantEntity))
                {
                    continue;
                }

                UpdateSingleMutant(world, mutantEntity, dt);
            }
        }

        private void UpdateSingleMutant(EcsWorld world, Entity mutantEntity, float dt)
        {
            ref MutantAI ai = ref world.Get<MutantAI>(mutantEntity);
            ref Transform2D transform = ref world.Get<Transform2D>(mutantEntity);

            TickHitFlash(world, mutantEntity, dt);

            float radius = world.TryGet(mutantEntity, out Collider2DData col) && col.Radius > 0f
                ? col.Radius
                : 0.45f;

            if (ai.IsDead)
            {
                UpdateDeadMutantRespawn(world, mutantEntity, ref ai, ref transform, radius, dt);
                return;
            }

            if (ai.AttackCooldown > 0f)
            {
                ai.AttackCooldown = MathF.Max(0f, ai.AttackCooldown - dt);
            }

            Vec2 startPos = transform.Position;
            Vec2 moveDir = Vec2.Zero;
            float moveSpeed = 0f;
            bool pursuing = false;

            Entity targetPlayer = FindNearestVisiblePlayer(world, startPos, ai.DetectionRadius, out Vec2 targetPos, out float targetRadius);
            if (targetPlayer.IsValid)
            {
                ai.HasInvestigateTarget = false;
                ai.InvestigateTimer = 0f;
                pursuing = true;
                UpdateChaseOrAttack(world, mutantEntity, targetPlayer, startPos, targetPos, radius, targetRadius, ref ai, dt, out moveDir, out moveSpeed);
            }
            else
            {
                TryHearNearestGunshot(startPos, ref ai);
                if (ai.HasInvestigateTarget)
                {
                    pursuing = UpdateInvestigateNoise(startPos, radius, ref ai, dt, out moveDir, out moveSpeed);
                }
                else
                {
                    UpdatePatrol(world, startPos, radius, ref ai, dt, out moveDir, out moveSpeed);
                }
            }

            Vec2 resolvedPos = MoveAndAvoidStuck(world, startPos, moveDir, moveSpeed, radius, pursuing, ref ai, dt);
            transform.Position = resolvedPos;
            ai.LastPos = resolvedPos;

            SyncVelocityAndFacing(world, mutantEntity, startPos, resolvedPos, dt);
        }

        private void UpdateBreatherTimers(float dt)
        {
            if (_killStreakResetTimer > 0f)
            {
                _killStreakResetTimer -= dt;
                if (_killStreakResetTimer <= 0f)
                {
                    _killStreakResetTimer = 0f;
                    _recentKillCount = 0;
                }
            }

            for (int i = _breatherZones.Count - 1; i >= 0; i--)
            {
                SpawnBreatherZone zone = _breatherZones[i];
                zone.RemainingSeconds -= dt;
                if (zone.RemainingSeconds <= 0f)
                {
                    _breatherZones.RemoveAt(i);
                }
                else
                {
                    _breatherZones[i] = zone;
                }
            }
        }

        private void CollectFrameGunshotsAndKills(EcsWorld world)
        {
            _gunshotPositions.Clear();
            List<CombatEvent> events = world.FrameEvents;
            for (int i = 0; i < events.Count; i++)
            {
                CombatEvent ev = events[i];
                if (ev.Type == CombatEventType.ShotFired)
                {
                    _gunshotPositions.Add(ev.Position);
                }
                else if (ev.Type == CombatEventType.EntityDied && ev.SubType == (byte)EntityKind.Mutant)
                {
                    RegisterMutantKill(ev.Position);
                }
            }
        }

        private void RegisterMutantKill(Vec2 killPos)
        {
            _recentKillCount++;
            _killStreakResetTimer = KillStreakResetSeconds;

            if (_recentKillCount % KillsPerBreatherStep != 0)
            {
                return;
            }

            float duration = GetBreatherCooldownSeconds(_recentKillCount);
            float mergeRadiusSq = (BreatherZoneRadius * 0.5f) * (BreatherZoneRadius * 0.5f);

            for (int i = 0; i < _breatherZones.Count; i++)
            {
                if (Vec2.DistanceSquared(_breatherZones[i].Center, killPos) <= mergeRadiusSq)
                {
                    SpawnBreatherZone existing = _breatherZones[i];
                    existing.Center = killPos;
                    existing.RemainingSeconds = MathF.Max(existing.RemainingSeconds, duration);
                    _breatherZones[i] = existing;
                    return;
                }
            }

            _breatherZones.Add(new SpawnBreatherZone
            {
                Center = killPos,
                RemainingSeconds = duration
            });
        }

        private bool IsPositionInBreatherCooldown(Vec2 pos)
        {
            float radiusSq = BreatherZoneRadius * BreatherZoneRadius;
            for (int i = 0; i < _breatherZones.Count; i++)
            {
                if (Vec2.DistanceSquared(_breatherZones[i].Center, pos) <= radiusSq)
                {
                    return true;
                }
            }

            return false;
        }

        private void UpdateDeadMutantRespawn(
            EcsWorld world,
            Entity mutantEntity,
            ref MutantAI ai,
            ref Transform2D transform,
            float radius,
            float dt)
        {
            if (IsPositionInBreatherCooldown(ai.OriginPos))
            {
                return;
            }

            ai.RespawnTimer -= dt;
            if (ai.RespawnTimer <= 0f)
            {
                RespawnMutant(world, mutantEntity, ref ai, ref transform, radius);
            }
        }

        private void UpdateChaseOrAttack(
            EcsWorld world,
            Entity mutantEntity,
            Entity targetPlayer,
            Vec2 startPos,
            Vec2 targetPos,
            float radius,
            float targetRadius,
            ref MutantAI ai,
            float dt,
            out Vec2 moveDir,
            out float moveSpeed)
        {
            Vec2 toTarget = targetPos - startPos;
            float dist = toTarget.Magnitude;
            float attackRange = radius + targetRadius + AttackRangeMargin;

            if (dist <= attackRange)
            {
                moveDir = Vec2.Zero;
                moveSpeed = 0f;
                if (ai.AttackCooldown <= 0f)
                {
                    PerformMeleeAttack(world, mutantEntity, targetPlayer, ref ai, targetPos, toTarget);
                }
                return;
            }

            Vec2 desiredDir = dist > 1e-5f ? (toTarget / dist) : Vec2.Right;
            moveDir = ComputeChaseDirection(startPos, desiredDir, radius, ref ai, dt);
            moveSpeed = ai.MoveSpeed;
        }

        private void TryHearNearestGunshot(Vec2 startPos, ref MutantAI ai)
        {
            if (_gunshotPositions.Count == 0)
            {
                return;
            }

            float bestShotSq = GunshotAlertRadius * GunshotAlertRadius;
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

        private bool UpdateInvestigateNoise(
            Vec2 startPos,
            float radius,
            ref MutantAI ai,
            float dt,
            out Vec2 moveDir,
            out float moveSpeed)
        {
            ai.InvestigateTimer -= dt;
            Vec2 toNoise = ai.InvestigatePos - startPos;
            float distToNoise = toNoise.Magnitude;

            if (ai.InvestigateTimer <= 0f || distToNoise <= 1.1f)
            {
                ai.HasInvestigateTarget = false;
                ai.InvestigateTimer = 0f;
                ai.PatrolWaitTimer = 0.6f;
                moveDir = Vec2.Zero;
                moveSpeed = 0f;
                return false;
            }

            Vec2 desiredDir = toNoise / distToNoise;
            moveDir = ComputeChaseDirection(startPos, desiredDir, radius, ref ai, dt);
            moveSpeed = ai.MoveSpeed;
            return true;
        }

        private void UpdatePatrol(
            EcsWorld world,
            Vec2 startPos,
            float radius,
            ref MutantAI ai,
            float dt,
            out Vec2 moveDir,
            out float moveSpeed)
        {
            moveDir = Vec2.Zero;
            moveSpeed = 0f;

            if (ai.PatrolWaitTimer > 0f)
            {
                ai.PatrolWaitTimer -= dt;
                if (ai.PatrolWaitTimer <= 0f)
                {
                    ai.PatrolTarget = PickPatrolTarget(world, ai.OriginPos, radius);
                }
                return;
            }

            Vec2 toPatrol = ai.PatrolTarget - startPos;
            float distToPatrol = toPatrol.Magnitude;
            if (distToPatrol <= 0.35f)
            {
                ai.PatrolWaitTimer = world.Rng.NextRange(0.8f, 2.2f);
                return;
            }

            Vec2 patrolDir = toPatrol / distToPatrol;
            if (_collision.CircleCastSolid(startPos, patrolDir, radius, 0.9f, out _))
            {
                ai.PatrolWaitTimer = world.Rng.NextRange(0.4f, 1.2f);
                return;
            }

            moveDir = patrolDir;
            moveSpeed = ai.PatrolSpeed > 0f
                ? ai.PatrolSpeed
                : (ai.MoveSpeed * PatrolSpeedMultiplier);
        }

        private Vec2 MoveAndAvoidStuck(
            EcsWorld world,
            Vec2 startPos,
            Vec2 moveDir,
            float moveSpeed,
            float radius,
            bool pursuing,
            ref MutantAI ai,
            float dt)
        {
            if (moveSpeed <= 0f || moveDir.SqrMagnitude <= 1e-4f)
            {
                return startPos;
            }

            Vec2 desiredPos = startPos + (moveDir * (moveSpeed * dt));
            Vec2 resolvedPos = _collision.ResolveCircleMovement(startPos, desiredPos, radius);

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

            return resolvedPos;
        }

        private static void TickHitFlash(EcsWorld world, Entity mutantEntity, float dt)
        {
            if (!world.Has<HealthData>(mutantEntity))
            {
                return;
            }

            ref HealthData hp = ref world.Get<HealthData>(mutantEntity);
            if (hp.HitFlashTimer > 0f)
            {
                hp.HitFlashTimer = MathF.Max(0f, hp.HitFlashTimer - dt);
            }
        }

        private static void SyncVelocityAndFacing(EcsWorld world, Entity mutantEntity, Vec2 startPos, Vec2 resolvedPos, float dt)
        {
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

        private Entity FindNearestVisiblePlayer(EcsWorld world, Vec2 mutantPos, float baseRadius, out Vec2 bestPos, out float bestRadius)
        {
            world.SpatialGrid.QueryRadius(mutantPos, baseRadius, _queryBuffer);

            Entity nearest = Entity.None;
            float bestDistSq = baseRadius * baseRadius;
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

                bool isStealth = false;
                if (world.TryGet(candidate, out SurvivorVitals vitals))
                {
                    if (!vitals.IsAlive)
                    {
                        continue;
                    }

                    isStealth = vitals.IsStealth;
                }

                Vec2 playerPos = world.Get<Transform2D>(candidate).Position;
                float distSq = Vec2.DistanceSquared(mutantPos, playerPos);
                if (distSq > bestDistSq)
                {
                    continue;
                }

                if (!CanDetectPlayer(mutantPos, playerPos, distSq, baseRadius, isStealth))
                {
                    continue;
                }

                bestDistSq = distSq;
                nearest = candidate;
                bestPos = playerPos;
                bestRadius = world.TryGet(candidate, out Collider2DData col) && col.Radius > 0f
                    ? col.Radius
                    : PlayerMovementSystem.DefaultPlayerRadius;
            }

            return nearest;
        }

        private bool CanDetectPlayer(Vec2 mutantPos, Vec2 playerPos, float distSq, float baseRadius, bool isStealth)
        {
            if (!isStealth)
            {
                return distSq <= (baseRadius * baseRadius);
            }

            // Touching a mutant directly always reveals the player.
            if (distSq <= (StealthTouchDetectRadius * StealthTouchDetectRadius))
            {
                return true;
            }

            // Holding Shift behind a tree or obstacle breaks the mutant's line of sight.
            if (_collision.IsLineBlockedByCover(mutantPos, playerPos))
            {
                return false;
            }

            float effectiveRadius = baseRadius * StealthDetectionMultiplier;
            if (_collision.IsConcealedByCover(playerPos))
            {
                effectiveRadius *= CoverStealthMultiplier;
            }

            return distSq <= (effectiveRadius * effectiveRadius);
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
            Vec2 spawnPos = PickSafeRespawnPosition(world, ai.OriginPos, radius);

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

        private Vec2 PickSafeRespawnPosition(EcsWorld world, Vec2 originPos, float radius)
        {
            Vec2 bestPos = originPos;
            float bestPlayerDistSq = -1f;
            float baseAngle = world.Rng.NextFloat() * (MathF.PI * 2f);

            // Prefer spots farther from alive players so mobs never pop up right in front of the player.
            for (int ring = 0; ring < 2; ring++)
            {
                float offsetDist = ring == 0 ? RespawnFarOffsetDistance : RespawnOffsetDistance;
                for (int a = 0; a < 8; a++)
                {
                    float angle = baseAngle + (a * (MathF.PI * 0.25f));
                    Vec2 candidate = originPos + (Vec2.FromAngle(angle) * offsetDist);
                    if (_collision.OverlapsSolid(candidate, radius))
                    {
                        continue;
                    }

                    float nearestPlayerSq = GetNearestAlivePlayerDistSq(world, candidate);
                    if (nearestPlayerSq > bestPlayerDistSq)
                    {
                        bestPlayerDistSq = nearestPlayerSq;
                        bestPos = candidate;
                    }
                }
            }

            return bestPos;
        }

        private float GetNearestAlivePlayerDistSq(EcsWorld world, Vec2 point)
        {
            ComponentStore<PlayerTag> players = world.GetStore<PlayerTag>();
            ReadOnlySpan<int> playerIds = players.DenseEntityIds;
            float minDistSq = float.MaxValue;

            for (int i = 0; i < playerIds.Length; i++)
            {
                Entity player = world.GetEntityById(playerIds[i]);
                if (!world.IsAlive(player) || !world.Has<Transform2D>(player))
                {
                    continue;
                }

                if (world.TryGet(player, out SurvivorVitals vitals) && !vitals.IsAlive)
                {
                    continue;
                }

                float dSq = Vec2.DistanceSquared(point, world.Get<Transform2D>(player).Position);
                if (dSq < minDistSq)
                {
                    minDistSq = dSq;
                }
            }

            return minDistSq;
        }
    }
}
#endif
