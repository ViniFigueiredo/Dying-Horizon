using System;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Shared.Systems
{
    public sealed class PlayerMovementSystem : IEcsSystem
    {
        public const float DefaultMoveSpeed = 4.5f;
        public const float SprintMoveSpeed = 6.6f;
        public const float StealthMoveSpeed = 2.25f;
        public const float DefaultPlayerRadius = 0.32f;
        public const float SprintMinStamina = 5.0f;
        public const float SprintStaminaDrainPerSec = 32.0f;
        public const float StaminaRegenPerSec = 15.0f;

        private readonly WorldCollision _collision;
        private readonly float _moveSpeed;

        public PlayerMovementSystem(WorldCollision collision, float moveSpeed = DefaultMoveSpeed)
        {
            _collision = collision ?? throw new ArgumentNullException(nameof(collision));
            _moveSpeed = moveSpeed;
        }

        public float MoveSpeed => _moveSpeed;

        public void Update(EcsWorld world, float dt)
        {
            ComponentStore<PlayerTag> players = world.GetStore<PlayerTag>();
            ReadOnlySpan<int> playerIds = players.DenseEntityIds;

            for (int i = 0; i < playerIds.Length; i++)
            {
                Entity entity = world.GetEntityById(playerIds[i]);
                if (!entity.IsValid)
                {
                    continue;
                }

                StepSinglePlayer(world, entity, dt);
            }
        }

        public void StepSinglePlayer(EcsWorld world, Entity playerEntity, float dt)
        {
            if (!world.IsAlive(playerEntity) ||
                !world.Has<Transform2D>(playerEntity) ||
                !world.Has<PlayerInputState>(playerEntity))
            {
                return;
            }

            ref Transform2D transform = ref world.Get<Transform2D>(playerEntity);
            PlayerInputState input = world.Get<PlayerInputState>(playerEntity);
            bool hasVitals = world.Has<SurvivorVitals>(playerEntity);

            if (hasVitals)
            {
                ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(playerEntity);
                if (!vitals.IsAlive)
                {
                    vitals.StatusFlags = (byte)(vitals.StatusFlags & ~(SurvivorStatusFlags.Sprinting | SurvivorStatusFlags.Stealth));
                    if (world.Has<Velocity2D>(playerEntity))
                    {
                        world.Get<Velocity2D>(playerEntity).Value = Vec2.Zero;
                    }

                    if (world.Has<FacingState>(playerEntity))
                    {
                        world.Get<FacingState>(playerEntity).IsMoving = false;
                    }

                    return;
                }
            }

            float radius = DefaultPlayerRadius;
            if (world.TryGet(playerEntity, out Collider2DData col) && col.Radius > 0f)
            {
                radius = col.Radius;
            }

            Velocity2D velocity = world.TryGet(playerEntity, out Velocity2D existingVel) ? existingVel : default;
            FacingState facing = world.TryGet(playerEntity, out FacingState existingFace)
                ? existingFace
                : new FacingState(Vec2.Right, false, false);

            if (hasVitals)
            {
                ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(playerEntity);
                StepSinglePlayer(_collision, ref transform, ref velocity, ref facing, ref vitals, in input, radius, dt, _moveSpeed);
            }
            else
            {
                StepSinglePlayer(_collision, ref transform, ref velocity, ref facing, in input, radius, dt, _moveSpeed);
            }

            if (world.Has<Velocity2D>(playerEntity))
            {
                world.Get<Velocity2D>(playerEntity) = velocity;
            }

            if (world.Has<FacingState>(playerEntity))
            {
                world.Get<FacingState>(playerEntity) = facing;
            }
        }

        // Shared by server simulation and client prediction so sprint velocity and stamina stay in sync.
        public static void StepSinglePlayer(
            WorldCollision collision,
            ref Transform2D transform,
            ref Velocity2D velocity,
            ref FacingState facing,
            ref SurvivorVitals vitals,
            in PlayerInputState input,
            float colliderRadius,
            float dt,
            float moveSpeed = DefaultMoveSpeed)
        {
            Vec2 clampedInput = input.MoveInput.ClampMagnitude(1.0f);
            bool isMoving = clampedInput.SqrMagnitude > 0.0025f;
            bool wantsStealth = (input.ActionFlags & ActionFlags.Stealth) != 0;
            bool wantsSprint = !wantsStealth && (input.ActionFlags & ActionFlags.Sprint) != 0;
            bool wasSprinting = (vitals.StatusFlags & SurvivorStatusFlags.Sprinting) != 0;

            bool isSprinting = wantsSprint && isMoving && (wasSprinting
                ? vitals.Stamina > 0.01f
                : vitals.Stamina > SprintMinStamina);

            if (wantsStealth)
            {
                vitals.StatusFlags |= SurvivorStatusFlags.Stealth;
            }
            else
            {
                vitals.StatusFlags = (byte)(vitals.StatusFlags & ~SurvivorStatusFlags.Stealth);
            }

            if (isSprinting)
            {
                vitals.Stamina = MathF.Max(0f, vitals.Stamina - (SprintStaminaDrainPerSec * dt));
                vitals.StatusFlags |= SurvivorStatusFlags.Sprinting;
            }
            else
            {
                vitals.StatusFlags = (byte)(vitals.StatusFlags & ~SurvivorStatusFlags.Sprinting);
                float regenMult = 1.0f;
                if (vitals.Hunger < 25f) regenMult *= 0.5f;
                if (vitals.Thirst < 25f) regenMult *= 0.5f;
                vitals.Stamina = MathF.Min(100f, vitals.Stamina + (StaminaRegenPerSec * regenMult * dt));
            }

            float speedMultiplier = 1.0f;
            if (wantsStealth)
            {
                speedMultiplier = StealthMoveSpeed / DefaultMoveSpeed;
            }
            else if (isSprinting)
            {
                speedMultiplier = SprintMoveSpeed / DefaultMoveSpeed;
            }

            float effectiveSpeed = moveSpeed * speedMultiplier;

            StepMovementCore(collision, ref transform, ref velocity, ref facing, clampedInput, input.AimDirection, colliderRadius, dt, effectiveSpeed);
        }

        public static void StepSinglePlayer(
            WorldCollision collision,
            ref Transform2D transform,
            ref Velocity2D velocity,
            ref FacingState facing,
            in PlayerInputState input,
            float colliderRadius,
            float dt,
            float moveSpeed = DefaultMoveSpeed)
        {
            Vec2 clampedInput = input.MoveInput.ClampMagnitude(1.0f);
            bool isMoving = clampedInput.SqrMagnitude > 0.0025f;
            bool wantsStealth = (input.ActionFlags & ActionFlags.Stealth) != 0;
            bool wantsSprint = !wantsStealth && (input.ActionFlags & ActionFlags.Sprint) != 0;

            float speedMultiplier = 1.0f;
            if (wantsStealth)
            {
                speedMultiplier = StealthMoveSpeed / DefaultMoveSpeed;
            }
            else if (wantsSprint && isMoving)
            {
                speedMultiplier = SprintMoveSpeed / DefaultMoveSpeed;
            }

            float effectiveSpeed = moveSpeed * speedMultiplier;

            StepMovementCore(collision, ref transform, ref velocity, ref facing, clampedInput, input.AimDirection, colliderRadius, dt, effectiveSpeed);
        }

        private static void StepMovementCore(
            WorldCollision collision,
            ref Transform2D transform,
            ref Velocity2D velocity,
            ref FacingState facing,
            Vec2 clampedInput,
            Vec2 aimDirection,
            float colliderRadius,
            float dt,
            float effectiveSpeed)
        {
            Vec2 desiredVelocity = clampedInput * effectiveSpeed;
            Vec2 startPos = transform.Position;
            Vec2 desiredPos = startPos + (desiredVelocity * dt);

            Vec2 resolvedPos = collision != null
                ? collision.ResolveCircleMovement(startPos, desiredPos, colliderRadius)
                : desiredPos;

            transform.Position = resolvedPos;
            velocity.Value = dt > 1e-6f ? (resolvedPos - startPos) / dt : Vec2.Zero;

            if (aimDirection.SqrMagnitude > 1e-4f)
            {
                facing.AimDirection = aimDirection.Normalized;
            }
            else if (facing.AimDirection.SqrMagnitude <= 1e-4f)
            {
                facing.AimDirection = Vec2.Right;
            }

            transform.RotationRad = facing.AimDirection.ToAngle();
            facing.IsMoving = clampedInput.SqrMagnitude > 0.0025f;

            if (MathF.Abs(facing.AimDirection.X) > 0.05f)
            {
                facing.FlipX = facing.AimDirection.X < 0f;
            }
            else if (MathF.Abs(clampedInput.X) > 0.05f)
            {
                facing.FlipX = clampedInput.X < 0f;
            }
        }
    }
}
