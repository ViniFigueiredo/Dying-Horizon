#if !DH_WEBGL_THIN_CLIENT
using System;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Shared.Systems
{
    public sealed class SurvivalVitalsSystem : IEcsSystem
    {
        public const float HungerDrainPerSec = 0.22f;
        public const float ThirstDrainPerSec = 0.32f;
        public const float StarvationDamagePerSec = 1.0f;
        public const float BleedingDamagePerSec = 1.25f;
        public const float SafeAirRadDecayPerSec = 1.8f;
        public const float IrradiatedThreshold = 15.0f;
        public const float RespawnDelaySeconds = 5.0f;

        public const float BandageHealAmount = 15.0f;
        public const float MedkitHealAmount = 55.0f;
        public const float RationHungerRestore = 45.0f;
        public const float RationHealAmount = 5.0f;
        public const float WaterThirstRestore = 50.0f;
        public const float WaterStaminaRestore = 15.0f;
        public const float AntiRadReduceAmount = 45.0f;

        private readonly WorldGenerator _worldGenerator;
        private readonly Vec2[] _spawnPoints;
        private int _nextSpawnIndex;

        public SurvivalVitalsSystem(WorldGenerator worldGenerator, Vec2[] spawnPoints = null)
        {
            _worldGenerator = worldGenerator ?? throw new ArgumentNullException(nameof(worldGenerator));
            _spawnPoints = (spawnPoints != null && spawnPoints.Length > 0)
                ? spawnPoints
                : _worldGenerator.GetPlayerSpawnPoints(32);
        }

        public Vec2 AllocateSpawnPoint()
        {
            if (_spawnPoints == null || _spawnPoints.Length == 0)
            {
                return Vec2.Zero;
            }

            Vec2 point = _spawnPoints[_nextSpawnIndex % _spawnPoints.Length];
            _nextSpawnIndex = (_nextSpawnIndex + 1) % _spawnPoints.Length;
            return point;
        }

        public static bool ApplyConsumableEffect(byte quickUseSlot, ref SurvivorVitals vitals)
        {
            switch (quickUseSlot)
            {
                case QuickUseSlot.Bandage:
                    vitals.StatusFlags = (byte)(vitals.StatusFlags & ~SurvivorStatusFlags.Bleeding);
                    vitals.Health = MathF.Min(vitals.MaxHealth, vitals.Health + BandageHealAmount);
                    return true;

                case QuickUseSlot.Medkit:
                    vitals.StatusFlags = (byte)(vitals.StatusFlags & ~SurvivorStatusFlags.Bleeding);
                    vitals.Health = MathF.Min(vitals.MaxHealth, vitals.Health + MedkitHealAmount);
                    return true;

                case QuickUseSlot.Ration:
                    vitals.Hunger = MathF.Min(100f, vitals.Hunger + RationHungerRestore);
                    vitals.Health = MathF.Min(vitals.MaxHealth, vitals.Health + RationHealAmount);
                    return true;

                case QuickUseSlot.Water:
                    vitals.Thirst = MathF.Min(100f, vitals.Thirst + WaterThirstRestore);
                    vitals.Stamina = MathF.Min(100f, vitals.Stamina + WaterStaminaRestore);
                    return true;

                case QuickUseSlot.AntiRad:
                    vitals.Radiation = MathF.Max(0f, vitals.Radiation - AntiRadReduceAmount);
                    if (vitals.Radiation < IrradiatedThreshold)
                    {
                        vitals.StatusFlags = (byte)(vitals.StatusFlags & ~SurvivorStatusFlags.Irradiated);
                    }
                    return true;

                default:
                    return false;
            }
        }

        public void Update(EcsWorld world, float dt)
        {
            world.AdvanceTimeOfDay(dt);

            ComponentStore<PlayerTag> players = world.GetStore<PlayerTag>();
            ReadOnlySpan<int> playerIds = players.DenseEntityIds;

            for (int i = 0; i < playerIds.Length; i++)
            {
                Entity player = world.GetEntityById(playerIds[i]);
                if (!world.IsAlive(player) ||
                    !world.Has<SurvivorVitals>(player) ||
                    !world.Has<Transform2D>(player))
                {
                    continue;
                }

                ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(player);
                ref Transform2D transform = ref world.Get<Transform2D>(player);
                uint playerNetId = world.TryGet(player, out NetworkIdentity netId) ? netId.NetId : 0u;

                if (vitals.HitFlashTimer > 0f)
                {
                    vitals.HitFlashTimer = MathF.Max(0f, vitals.HitFlashTimer - dt);
                }

                if (vitals.RunState == SurvivorRunState.Alive)
                {
                    if (world.Has<PlayerInputState>(player) && world.Has<SurvivorInventory>(player))
                    {
                        ref PlayerInputState input = ref world.Get<PlayerInputState>(player);
                        if (input.QuickUseSlot != QuickUseSlot.None)
                        {
                            byte slot = input.QuickUseSlot;
                            input.QuickUseSlot = QuickUseSlot.None;
                            ref SurvivorInventory inv = ref world.Get<SurvivorInventory>(player);

                            if (TryConsumeBackpackItem(slot, ref inv, ref vitals))
                            {
                                world.FrameEvents.Add(new CombatEvent
                                {
                                    Type = CombatEventType.ItemUsed,
                                    SourceNetId = playerNetId,
                                    TargetNetId = playerNetId,
                                    Position = transform.Position,
                                    Direction = Vec2.Zero,
                                    SubType = slot,
                                    Value = 1
                                });
                            }
                        }
                    }

                    vitals.Hunger = MathF.Max(0f, vitals.Hunger - (HungerDrainPerSec * dt));
                    vitals.Thirst = MathF.Max(0f, vitals.Thirst - (ThirstDrainPerSec * dt));

                    if (vitals.Hunger <= 0f || vitals.Thirst <= 0f)
                    {
                        vitals.Health = MathF.Max(0f, vitals.Health - (StarvationDamagePerSec * dt));
                    }

                    if ((vitals.StatusFlags & SurvivorStatusFlags.Bleeding) != 0)
                    {
                        vitals.Health = MathF.Max(0f, vitals.Health - (BleedingDamagePerSec * dt));
                    }

                    float radRate = _worldGenerator.GetRadiationRateAt(transform.Position.X, transform.Position.Y);
                    if (radRate > 0f)
                    {
                        vitals.Radiation = MathF.Min(100f, vitals.Radiation + (radRate * dt));
                    }
                    else
                    {
                        vitals.Radiation = MathF.Max(0f, vitals.Radiation - (SafeAirRadDecayPerSec * dt));
                    }

                    if (radRate > 0f || vitals.Radiation >= IrradiatedThreshold)
                    {
                        vitals.StatusFlags |= SurvivorStatusFlags.Irradiated;
                    }
                    else
                    {
                        vitals.StatusFlags = (byte)(vitals.StatusFlags & ~SurvivorStatusFlags.Irradiated);
                    }

                    if (vitals.Health <= 0f || vitals.Radiation >= 100f)
                    {
                        vitals.Health = 0f;
                        vitals.RunState = SurvivorRunState.Dead;
                        vitals.StatusFlags = SurvivorStatusFlags.None;
                        vitals.RespawnTimer = RespawnDelaySeconds;

                        if (world.Has<Velocity2D>(player))
                        {
                            world.Get<Velocity2D>(player).Value = Vec2.Zero;
                        }

                        world.FrameEvents.Add(new CombatEvent
                        {
                            Type = CombatEventType.EntityDied,
                            SourceNetId = 0u,
                            TargetNetId = playerNetId,
                            Position = transform.Position,
                            Direction = Vec2.Zero,
                            SubType = (byte)EntityKind.Player,
                            Value = 0
                        });
                    }
                }
                else
                {
                    vitals.RespawnTimer = MathF.Max(0f, vitals.RespawnTimer - dt);
                    bool manualRespawn = world.TryGet(player, out PlayerInputState input)
                        && (input.ActionFlags & ActionFlags.Respawn) != 0;

                    if (vitals.RespawnTimer <= 0f || manualRespawn)
                    {
                        Vec2 spawnPos = AllocateSpawnPoint();
                        transform.Position = spawnPos;
                        if (world.Has<Velocity2D>(player))
                        {
                            world.Get<Velocity2D>(player).Value = Vec2.Zero;
                        }

                        vitals.Health = vitals.MaxHealth > 0f ? vitals.MaxHealth : 100f;
                        vitals.Hunger = 100f;
                        vitals.Thirst = 100f;
                        vitals.Radiation = 0f;
                        vitals.Stamina = 100f;
                        vitals.StatusFlags = SurvivorStatusFlags.None;
                        vitals.RunState = SurvivorRunState.Alive;
                        vitals.RespawnTimer = 0f;
                        vitals.HitFlashTimer = 0f;

                        if (world.Has<SurvivorInventory>(player))
                        {
                            world.Get<SurvivorInventory>(player).EnsureStarterKit();
                        }

                        world.FrameEvents.Add(new CombatEvent
                        {
                            Type = CombatEventType.PlayerRespawned,
                            SourceNetId = playerNetId,
                            TargetNetId = playerNetId,
                            Position = spawnPos,
                            Direction = Vec2.Zero,
                            SubType = (byte)EntityKind.Player,
                            Value = 0
                        });
                    }
                }
            }
        }

        private static bool TryConsumeBackpackItem(byte slot, ref SurvivorInventory inv, ref SurvivorVitals vitals)
        {
            switch (slot)
            {
                case QuickUseSlot.Bandage:
                    if (inv.Bandages == 0) return false;
                    inv.Bandages--;
                    return ApplyConsumableEffect(QuickUseSlot.Bandage, ref vitals);

                case QuickUseSlot.Medkit:
                    if (inv.Medkits == 0) return false;
                    inv.Medkits--;
                    return ApplyConsumableEffect(QuickUseSlot.Medkit, ref vitals);

                case QuickUseSlot.Ration:
                    if (inv.Rations == 0) return false;
                    inv.Rations--;
                    return ApplyConsumableEffect(QuickUseSlot.Ration, ref vitals);

                case QuickUseSlot.Water:
                    if (inv.WaterBottles == 0) return false;
                    inv.WaterBottles--;
                    return ApplyConsumableEffect(QuickUseSlot.Water, ref vitals);

                case QuickUseSlot.AntiRad:
                    if (inv.AntiRads == 0) return false;
                    inv.AntiRads--;
                    return ApplyConsumableEffect(QuickUseSlot.AntiRad, ref vitals);

                default:
                    return false;
            }
        }
    }
}
#endif
