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
                Entity player = world.GetEntityById(playerIds[i]);
                if (player.IsValid)
                {
                    StepSinglePlayer(world, player, dt);
                }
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
                    StopDeadPlayer(world, playerEntity, ref vitals);
                    return;
                }
            }

            float radius = GetPlayerColliderRadius(world, playerEntity);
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

        // Shared by server simulation and client prediction so movement and stamina stay identical.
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
            Vec2 moveDirection = input.MoveInput.ClampMagnitude(1.0f);
            bool isMoving = moveDirection.SqrMagnitude > 0.0025f;
            bool isStealth = (input.ActionFlags & ActionFlags.Stealth) != 0;
            bool wantsSprint = !isStealth && (input.ActionFlags & ActionFlags.Sprint) != 0;

            bool isSprinting = UpdatePostureAndStamina(ref vitals, isMoving, isStealth, wantsSprint, dt);
            float effectiveSpeed = CalculateEffectiveSpeed(moveSpeed, isStealth, isSprinting);

            MoveWithCollision(collision, ref transform, ref velocity, moveDirection, effectiveSpeed, colliderRadius, dt);
            UpdateAimAndFacing(ref transform, ref facing, moveDirection, input.AimDirection, isMoving);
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
            Vec2 moveDirection = input.MoveInput.ClampMagnitude(1.0f);
            bool isMoving = moveDirection.SqrMagnitude > 0.0025f;
            bool isStealth = (input.ActionFlags & ActionFlags.Stealth) != 0;
            bool isSprinting = !isStealth && isMoving && (input.ActionFlags & ActionFlags.Sprint) != 0;

            float effectiveSpeed = CalculateEffectiveSpeed(moveSpeed, isStealth, isSprinting);

            MoveWithCollision(collision, ref transform, ref velocity, moveDirection, effectiveSpeed, colliderRadius, dt);
            UpdateAimAndFacing(ref transform, ref facing, moveDirection, input.AimDirection, isMoving);
        }

        private static bool UpdatePostureAndStamina(
            ref SurvivorVitals vitals,
            bool isMoving,
            bool isStealth,
            bool wantsSprint,
            float dt)
        {
            SetFlag(ref vitals.StatusFlags, SurvivorStatusFlags.Stealth, isStealth);

            bool wasSprinting = (vitals.StatusFlags & SurvivorStatusFlags.Sprinting) != 0;
            float requiredStamina = wasSprinting ? 0.01f : SprintMinStamina;
            bool isSprinting = wantsSprint && isMoving && vitals.Stamina > requiredStamina;

            SetFlag(ref vitals.StatusFlags, SurvivorStatusFlags.Sprinting, isSprinting);

            if (isSprinting)
            {
                vitals.Stamina = MathF.Max(0f, vitals.Stamina - (SprintStaminaDrainPerSec * dt));
            }
            else
            {
                float regenRate = StaminaRegenPerSec;
                if (vitals.Hunger < 25f) regenRate *= 0.5f;
                if (vitals.Thirst < 25f) regenRate *= 0.5f;
                vitals.Stamina = MathF.Min(100f, vitals.Stamina + (regenRate * dt));
            }

            return isSprinting;
        }

        private static float CalculateEffectiveSpeed(float baseSpeed, bool isStealth, bool isSprinting)
        {
            if (isStealth)
            {
                return baseSpeed * (StealthMoveSpeed / DefaultMoveSpeed);
            }

            if (isSprinting)
            {
                return baseSpeed * (SprintMoveSpeed / DefaultMoveSpeed);
            }

            return baseSpeed;
        }

        private static void MoveWithCollision(
            WorldCollision collision,
            ref Transform2D transform,
            ref Velocity2D velocity,
            Vec2 moveDirection,
            float speed,
            float colliderRadius,
            float dt)
        {
            Vec2 startPos = transform.Position;
            Vec2 desiredPos = startPos + (moveDirection * (speed * dt));

            Vec2 finalPos = collision != null
                ? collision.ResolveCircleMovement(startPos, desiredPos, colliderRadius)
                : desiredPos;

            transform.Position = finalPos;
            velocity.Value = dt > 1e-6f ? (finalPos - startPos) / dt : Vec2.Zero;
        }

        private static void UpdateAimAndFacing(
            ref Transform2D transform,
            ref FacingState facing,
            Vec2 moveDirection,
            Vec2 aimDirection,
            bool isMoving)
        {
            if (aimDirection.SqrMagnitude > 1e-4f)
            {
                facing.AimDirection = aimDirection.Normalized;
            }
            else if (facing.AimDirection.SqrMagnitude <= 1e-4f)
            {
                facing.AimDirection = Vec2.Right;
            }

            transform.RotationRad = facing.AimDirection.ToAngle();
            facing.IsMoving = isMoving;

            if (MathF.Abs(facing.AimDirection.X) > 0.05f)
            {
                facing.FlipX = facing.AimDirection.X < 0f;
            }
            else if (MathF.Abs(moveDirection.X) > 0.05f)
            {
                facing.FlipX = moveDirection.X < 0f;
            }
        }

        private static void StopDeadPlayer(EcsWorld world, Entity playerEntity, ref SurvivorVitals vitals)
        {
            SetFlag(ref vitals.StatusFlags, SurvivorStatusFlags.Sprinting, false);
            SetFlag(ref vitals.StatusFlags, SurvivorStatusFlags.Stealth, false);

            if (world.Has<Velocity2D>(playerEntity))
            {
                world.Get<Velocity2D>(playerEntity).Value = Vec2.Zero;
            }

            if (world.Has<FacingState>(playerEntity))
            {
                world.Get<FacingState>(playerEntity).IsMoving = false;
            }
        }

        private static float GetPlayerColliderRadius(EcsWorld world, Entity playerEntity)
        {
            if (world.TryGet(playerEntity, out Collider2DData col) && col.Radius > 0f)
            {
                return col.Radius;
            }

            return DefaultPlayerRadius;
        }

        private static void SetFlag(ref byte flags, byte bit, bool enabled)
        {
            if (enabled)
            {
                flags |= bit;
            }
            else
            {
                flags = (byte)(flags & ~bit);
            }
        }
    }
}
