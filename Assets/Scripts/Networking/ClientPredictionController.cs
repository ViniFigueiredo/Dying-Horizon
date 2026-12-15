using System;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using DyingHorizon.Shared.Systems;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Client
{
    public sealed class ClientPredictionController
    {
        public const int RingBufferCapacity = 64;
        public const float SmallErrorThreshold = 0.08f;
        public const float SnapErrorThreshold = 2.0f;

        private struct BufferedInput
        {
            public bool Valid;
            public C2S_Input Input;
            public float DeltaTime;
        }

        private readonly BufferedInput[] _ring = new BufferedInput[RingBufferCapacity];
        private uint _nextInputSeq = 1u;
        private uint _lastAckedSeq;

        public uint LastSentInputSeq => _nextInputSeq > 1u ? _nextInputSeq - 1u : 0u;
        public uint LastAckedInputSeq => _lastAckedSeq;
        public Vec2 VisualCorrectionOffset { get; private set; }
        public float LastReconciliationError { get; private set; }
        public int PendingUnackedCount { get; private set; }

        public void Reset()
        {
            Array.Clear(_ring, 0, _ring.Length);
            _nextInputSeq = 1u;
            _lastAckedSeq = 0u;
            VisualCorrectionOffset = Vec2.Zero;
            LastReconciliationError = 0f;
            PendingUnackedCount = 0;
        }

        public void RecordAndPredict(
            EcsWorld world,
            Entity localPlayer,
            WorldCollision collision,
            ref C2S_Input input,
            float dt)
        {
            uint seq = _nextInputSeq++;
            if (_nextInputSeq == 0u)
            {
                _nextInputSeq = 1u;
            }

            input.InputSeq = seq;
            int slot = (int)(seq % RingBufferCapacity);
            _ring[slot] = new BufferedInput
            {
                Valid = true,
                Input = input,
                DeltaTime = dt
            };

            if (world == null || !world.IsAlive(localPlayer) || !world.Has<Transform2D>(localPlayer))
            {
                return;
            }

            if (world.TryGet(localPlayer, out SurvivorVitals vitals) && !vitals.IsAlive)
            {
                return;
            }

            ApplyInputStep(world, localPlayer, collision, in input, dt);
            RecalculatePendingCount();
        }

        public void Reconcile(
            EcsWorld world,
            Entity localPlayer,
            WorldCollision collision,
            uint lastProcessedInputSeq,
            Vec2 authoritativePos,
            Vec2 authoritativeVel,
            float authoritativeAimRad,
            bool isAlive)
        {
            if (world == null || !world.IsAlive(localPlayer) || !world.Has<Transform2D>(localPlayer))
            {
                return;
            }

            if (lastProcessedInputSeq > _lastAckedSeq)
            {
                _lastAckedSeq = lastProcessedInputSeq;
            }

            for (int i = 0; i < RingBufferCapacity; i++)
            {
                if (_ring[i].Valid && _ring[i].Input.InputSeq <= _lastAckedSeq)
                {
                    _ring[i].Valid = false;
                }
            }

            Vec2 previousVisualPos = world.Get<Transform2D>(localPlayer).Position + VisualCorrectionOffset;

            ref Transform2D transform = ref world.Get<Transform2D>(localPlayer);
            transform.Position = authoritativePos;
            transform.RotationRad = authoritativeAimRad;

            if (world.Has<Velocity2D>(localPlayer))
            {
                world.Get<Velocity2D>(localPlayer).Value = authoritativeVel;
            }

            int replayed = 0;
            if (isAlive)
            {
                uint seq = _lastAckedSeq + 1u;
                uint endSeq = LastSentInputSeq;
                int guard = 0;

                while (seq <= endSeq && guard < RingBufferCapacity)
                {
                    int slot = (int)(seq % RingBufferCapacity);
                    if (_ring[slot].Valid && _ring[slot].Input.InputSeq == seq)
                    {
                        ApplyInputStep(world, localPlayer, collision, in _ring[slot].Input, _ring[slot].DeltaTime);
                        replayed++;
                    }

                    seq++;
                    guard++;
                }
            }

            PendingUnackedCount = replayed;

            Vec2 reconciledPos = world.Get<Transform2D>(localPlayer).Position;
            Vec2 errorVec = previousVisualPos - reconciledPos;
            float errorDist = errorVec.Magnitude;
            LastReconciliationError = errorDist;

            if (errorDist >= SnapErrorThreshold || !isAlive)
            {
                // Snap immediately on respawn teleports or large desyncs.
                VisualCorrectionOffset = Vec2.Zero;
            }
            else if (errorDist > 0.001f)
            {
                VisualCorrectionOffset = errorVec;
            }
        }

        public void DecayVisualCorrection(float dt)
        {
            float mag = VisualCorrectionOffset.Magnitude;
            if (mag <= 0.0005f)
            {
                VisualCorrectionOffset = Vec2.Zero;
                return;
            }

            float decayRate = mag < SmallErrorThreshold ? 14f : 22f;
            float factor = MathF.Exp(-decayRate * dt);
            VisualCorrectionOffset = VisualCorrectionOffset * factor;
        }

        private static void ApplyInputStep(
            EcsWorld world,
            Entity localPlayer,
            WorldCollision collision,
            in C2S_Input input,
            float dt)
        {
            var inputState = new PlayerInputState
            {
                LastInputSeq = input.InputSeq,
                MoveInput = new Vec2(input.MoveX, input.MoveY),
                AimDirection = new Vec2(input.AimX, input.AimY),
                ActionFlags = input.ActionFlags,
                RequestedWeaponSlot = input.WeaponSlot,
                QuickUseSlot = input.QuickUseSlot
            };

            world.Set(localPlayer, in inputState);

            float radius = PlayerMovementSystem.DefaultPlayerRadius;
            if (world.TryGet(localPlayer, out Collider2DData col) && col.Radius > 0f)
            {
                radius = col.Radius;
            }

            ref Transform2D transform = ref world.Get<Transform2D>(localPlayer);
            Velocity2D velocity = world.TryGet(localPlayer, out Velocity2D existingVel) ? existingVel : default;
            FacingState facing = world.TryGet(localPlayer, out FacingState existingFacing)
                ? existingFacing
                : new FacingState(Vec2.Right, false, false);

            if (world.Has<SurvivorVitals>(localPlayer))
            {
                ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(localPlayer);
                PlayerMovementSystem.StepSinglePlayer(
                    collision,
                    ref transform,
                    ref velocity,
                    ref facing,
                    ref vitals,
                    in inputState,
                    radius,
                    dt,
                    PlayerMovementSystem.DefaultMoveSpeed);
            }
            else
            {
                PlayerMovementSystem.StepSinglePlayer(
                    collision,
                    ref transform,
                    ref velocity,
                    ref facing,
                    in inputState,
                    radius,
                    dt,
                    PlayerMovementSystem.DefaultMoveSpeed);
            }

            world.Set(localPlayer, in velocity);
            world.Set(localPlayer, in facing);
        }

        private void RecalculatePendingCount()
        {
            int count = 0;
            for (int i = 0; i < RingBufferCapacity; i++)
            {
                if (_ring[i].Valid && _ring[i].Input.InputSeq > _lastAckedSeq)
                {
                    count++;
                }
            }

            PendingUnackedCount = count;
        }
    }
}
