using System;
using System.Linq;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Systems;
using DyingHorizon.Shared.World;
using Xunit;

namespace DyingHorizon.Shared.Tests
{
    public sealed class GameplaySystemsTests
    {
        private static WorldCollision CreateFlatOpenWorldCollision(out WorldGenerator gen, out Vec2 openPos, int seed = 2026)
        {
            gen = new WorldGenerator(new WorldConfig(seed));
            var collision = new WorldCollision(gen);
            Vec2[] spawns = gen.GetPlayerSpawnPoints(16);
            openPos = spawns[0];
            return collision;
        }

        private static Entity SpawnTestPlayer(EcsWorld world, Vec2 pos, uint sessionId = 1u)
        {
            Entity e = world.CreateEntity();
            uint netId = world.AllocateNetworkId();
            world.RegisterNetworkEntity(netId, e);

            world.Set(e, new NetworkIdentity(netId, EntityKind.Player, 0, true));
            world.Set(e, new PlayerTag(sessionId));
            world.Set(e, new Transform2D(pos));
            world.Set(e, new Velocity2D(Vec2.Zero));
            world.Set(e, new Collider2DData(PlayerMovementSystem.DefaultPlayerRadius, true, false));
            world.Set(e, new FacingState(Vec2.Right, false, false));
            world.Set(e, PlayerInputState.CreateDefault());
            world.Set(e, SurvivorVitals.CreateDefault());
            world.Set(e, SurvivorInventory.CreateDefault());
            world.Set(e, WeaponInventory.CreateDefault());
            return e;
        }

        private static Entity SpawnTestMutant(EcsWorld world, MutantKind kind, Vec2 pos)
        {
            Entity e = world.CreateEntity();
            uint netId = world.AllocateNetworkId();
            world.RegisterNetworkEntity(netId, e);

            MutantAI.GetStats(kind, out float maxHp, out float radius, out _, out _, out _, out _);
            world.Set(e, new NetworkIdentity(netId, EntityKind.Mutant, (byte)kind, true));
            world.Set(e, new Transform2D(pos));
            world.Set(e, new Velocity2D(Vec2.Zero));
            world.Set(e, new Collider2DData(radius, true, false));
            world.Set(e, new FacingState(Vec2.Right, false, false));
            world.Set(e, new HealthData(maxHp));
            world.Set(e, MutantAI.Create(kind, pos));
            return e;
        }

        [Fact]
        public void PlayerMovementSystem_DiagonalNormalizedAndSlidesAlongSolidWall()
        {
            WorldCollision collision = CreateFlatOpenWorldCollision(out WorldGenerator gen, out Vec2 spawnPos);
            var movement = new PlayerMovementSystem(collision);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            Vec2 clearSpot = spawnPos;
            Entity pCardinal = SpawnTestPlayer(world, clearSpot, 1u);
            Entity pDiagonal = SpawnTestPlayer(world, clearSpot, 2u);

            ref PlayerInputState inC = ref world.Get<PlayerInputState>(pCardinal);
            inC.MoveInput = new Vec2(1f, 0f);
            inC.AimDirection = new Vec2(1f, 0f);

            ref PlayerInputState inD = ref world.Get<PlayerInputState>(pDiagonal);
            inD.MoveInput = new Vec2(1f, 1f);
            inD.AimDirection = new Vec2(-1f, 0f);

            movement.Update(world, dt);

            float distCardinal = Vec2.Distance(clearSpot, world.Get<Transform2D>(pCardinal).Position);
            float distDiagonal = Vec2.Distance(clearSpot, world.Get<Transform2D>(pDiagonal).Position);

            Assert.Equal(PlayerMovementSystem.DefaultMoveSpeed * dt, distCardinal, 3);
            Assert.Equal(distCardinal, distDiagonal, 3);
            Assert.True(world.Get<FacingState>(pDiagonal).FlipX);

            // Push against the ocean wall to verify tangential sliding without entering solid water.
            Vec2 outward = spawnPos.Normalized;
            Entity pWall = SpawnTestPlayer(world, spawnPos, 3u);
            for (int tick = 0; tick < 200; tick++)
            {
                ref PlayerInputState wIn = ref world.Get<PlayerInputState>(pWall);
                wIn.MoveInput = (outward + (outward.Perpendicular() * 0.6f)).Normalized;
                movement.StepSinglePlayer(world, pWall, dt);

                Vec2 cur = world.Get<Transform2D>(pWall).Position;
                Assert.False(collision.OverlapsSolid(cur, PlayerMovementSystem.DefaultPlayerRadius));
                Assert.NotEqual(BiomeType.DeepOcean, gen.GetBiomeAt(cur.X, cur.Y));
            }
        }

        [Fact]
        public void PlayerMovementSystem_SprintBoostsSpeedDrainsStaminaAndMatchesClientPrediction()
        {
            var cfg = new WorldConfig(2026, 16, 16);
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);
            var movement = new PlayerMovementSystem(collision);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            // Open chunk at (8,8) so the sprint path has no obstacles.
            var tiles = new TileData[cfg.ChunkSize * cfg.ChunkSize];
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new TileData(BiomeType.CoastalBeach, TileType.Sand, TileFlags.None, 0);
            }
            collision.PreloadChunk(new WorldChunk(8, 8, cfg.ChunkSize, 0, 0, tiles, Array.Empty<StaticPropPlacement>(), Array.Empty<ChunkSpawnAnchor>()));

            Vec2 start = new Vec2(2f, 8f);
            Entity serverPlayer = SpawnTestPlayer(world, start, 1u);

            Transform2D clientTf = new Transform2D(start);
            Velocity2D clientVel = default;
            FacingState clientFace = new FacingState(Vec2.Right, false, false);
            SurvivorVitals clientVitals = SurvivorVitals.CreateDefault();

            ref PlayerInputState inp = ref world.Get<PlayerInputState>(serverPlayer);
            inp.MoveInput = new Vec2(1f, 0f);
            inp.AimDirection = new Vec2(1f, 0f);
            inp.ActionFlags = ActionFlags.Sprint;

            movement.Update(world, dt);
            PlayerMovementSystem.StepSinglePlayer(
                collision, ref clientTf, ref clientVel, ref clientFace, ref clientVitals,
                in inp, PlayerMovementSystem.DefaultPlayerRadius, dt);

            float moved = Vec2.Distance(start, world.Get<Transform2D>(serverPlayer).Position);
            Assert.Equal(PlayerMovementSystem.SprintMoveSpeed * dt, moved, 3);
            Assert.Equal(100f - (PlayerMovementSystem.SprintStaminaDrainPerSec * dt), world.Get<SurvivorVitals>(serverPlayer).Stamina, 3);
            Assert.True(world.Get<SurvivorVitals>(serverPlayer).IsSprinting);

            Assert.Equal(world.Get<Transform2D>(serverPlayer).Position.X, clientTf.Position.X, 4);
            Assert.Equal(world.Get<SurvivorVitals>(serverPlayer).Stamina, clientVitals.Stamina, 4);
            Assert.Equal(world.Get<SurvivorVitals>(serverPlayer).StatusFlags, clientVitals.StatusFlags);

            // Low stamina (<= 5 when not already sprinting) blocks sprint start.
            ref SurvivorVitals lowV = ref world.Get<SurvivorVitals>(serverPlayer);
            lowV.Stamina = 4.0f;
            lowV.StatusFlags = SurvivorStatusFlags.None;
            Vec2 posBeforeLow = world.Get<Transform2D>(serverPlayer).Position;
            movement.Update(world, dt);
            float lowMoved = Vec2.Distance(posBeforeLow, world.Get<Transform2D>(serverPlayer).Position);
            Assert.Equal(PlayerMovementSystem.DefaultMoveSpeed * dt, lowMoved, 3);
            Assert.False(world.Get<SurvivorVitals>(serverPlayer).IsSprinting);

            // Stamina regen is slower when dehydrated/starving.
            ref SurvivorVitals regenV = ref world.Get<SurvivorVitals>(serverPlayer);
            regenV.Stamina = 50f;
            regenV.Hunger = 100f;
            regenV.Thirst = 100f;
            inp.ActionFlags = ActionFlags.None;
            inp.MoveInput = Vec2.Zero;
            movement.Update(world, 0.5f);
            float healthyGain = world.Get<SurvivorVitals>(serverPlayer).Stamina - 50f;
            Assert.Equal(PlayerMovementSystem.StaminaRegenPerSec * 0.5f, healthyGain, 3);

            regenV.Stamina = 50f;
            regenV.Hunger = 10f;
            regenV.Thirst = 10f;
            movement.Update(world, 0.5f);
            float starvingGain = world.Get<SurvivorVitals>(serverPlayer).Stamina - 50f;
            Assert.True(starvingGain < healthyGain * 0.5f);
        }

        [Fact]
        public void WeaponCombatAndProjectileSystems_FireRateAmmoReloadSpreadHitAndKill()
        {
            WorldCollision collision = CreateFlatOpenWorldCollision(out _, out Vec2 spawnPos);
            var spatial = new SpatialIndexSystem();
            var weaponSys = new WeaponCombatSystem(collision);
            var projSys = new ProjectileSystem(collision, pvpEnabled: false);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            Entity player = SpawnTestPlayer(world, spawnPos, 1u);
            Vec2 aimDir = -spawnPos.Normalized;
            Vec2 mutantPos = spawnPos + (aimDir * 2.0f);
            Entity mutant = SpawnTestMutant(world, MutantKind.Walker, mutantPos);
            float initialMutantHp = world.Get<HealthData>(mutant).Current;
            Assert.Equal(50f, initialMutantHp);

            spatial.Update(world, dt);

            ref PlayerInputState pIn = ref world.Get<PlayerInputState>(player);
            pIn.AimDirection = aimDir;
            pIn.ActionFlags = ActionFlags.Fire;
            weaponSys.Update(world, dt);

            Assert.Equal(11, world.Get<WeaponInventory>(player).Ammo0);
            Assert.Equal(1, world.GetStore<ProjectileData>().Count);
            Assert.Contains(world.FrameEvents, e => e.Type == CombatEventType.ShotFired);

            // Semi-auto pistol should not re-fire while trigger stays held.
            for (int t = 0; t < 10; t++)
            {
                weaponSys.Update(world, dt);
            }
            Assert.Equal(11, world.Get<WeaponInventory>(player).Ammo0);

            bool hitConfirmed = false;
            for (int t = 0; t < 15; t++)
            {
                world.ClearFrameEvents();
                spatial.Update(world, dt);
                projSys.Update(world, dt);
                world.FlushDestroyed();
                if (world.FrameEvents.Any(e => e.Type == CombatEventType.HitConfirm))
                {
                    hitConfirmed = true;
                    break;
                }
            }

            Assert.True(hitConfirmed);
            Assert.Equal(initialMutantHp - 25f, world.Get<HealthData>(mutant).Current, 2);
            Assert.True(world.Get<HealthData>(mutant).HitFlashTimer > 0f);
            Assert.True(Vec2.Distance(mutantPos, world.Get<Transform2D>(mutant).Position) > 0.05f);

            world.Get<SurvivorInventory>(player).UnlockWeapon(WeaponCatalog.SlotShotgun);
            world.Get<PlayerInputState>(player).RequestedWeaponSlot = (sbyte)WeaponCatalog.SlotShotgun;
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.None;
            weaponSys.Update(world, dt);
            Assert.Equal((sbyte)WeaponCatalog.SlotShotgun, world.Get<WeaponInventory>(player).ActiveSlot);

            world.Get<WeaponInventory>(player).FireCooldown = 0f;
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.Fire;
            weaponSys.Update(world, dt);
            Assert.Equal(4, world.GetStore<ProjectileData>().Count);

            bool mutantDied = false;
            for (int t = 0; t < 20; t++)
            {
                world.ClearFrameEvents();
                spatial.Update(world, dt);
                projSys.Update(world, dt);
                world.FlushDestroyed();
                if (world.FrameEvents.Any(e => e.Type == CombatEventType.EntityDied))
                {
                    mutantDied = true;
                    break;
                }
            }

            Assert.True(mutantDied);
            Assert.True(world.Get<MutantAI>(mutant).IsDead);
            Assert.Equal(1, world.Get<SurvivorInventory>(player).Kills);

            ref WeaponInventory wpn = ref world.Get<WeaponInventory>(player);
            wpn.ActiveSlot = (sbyte)WeaponCatalog.SlotPistol;
            wpn.Ammo0 = 0;
            wpn.Reserve0 = 20;
            wpn.FireCooldown = 0f;
            wpn.TriggerWasHeld = false;
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.Reload;
            weaponSys.Update(world, dt);

            Assert.Equal(12, world.Get<WeaponInventory>(player).Ammo0);
            Assert.Equal(8, world.Get<WeaponInventory>(player).Reserve0);
        }

        [Fact]
        public void WeaponCombatSystem_MeleeHatchetCleavesSilentWithKnockbackAndZeroAmmo()
        {
            WorldCollision collision = CreateFlatOpenWorldCollision(out _, out Vec2 spawnPos);
            var spatial = new SpatialIndexSystem();
            var weaponSys = new WeaponCombatSystem(collision);
            var mutantSys = new MutantAISystem(collision);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            Vec2 aimDir = -spawnPos.Normalized;
            Entity player = SpawnTestPlayer(world, spawnPos, 1u);
            Entity closeWalker = SpawnTestMutant(world, MutantKind.Walker, spawnPos + (aimDir * 1.2f));
            Entity distantWalker = SpawnTestMutant(world, MutantKind.Walker, spawnPos + (aimDir * 13.0f));
            Vec2 closeStart = world.Get<Transform2D>(closeWalker).Position;

            ref PlayerInputState inp = ref world.Get<PlayerInputState>(player);
            inp.RequestedWeaponSlot = PlayerInputState.WeaponSlotMelee;
            inp.AimDirection = aimDir;
            inp.ActionFlags = ActionFlags.Fire;

            spatial.Update(world, dt);
            weaponSys.Update(world, dt);

            Assert.Equal(PlayerInputState.WeaponSlotUnarmed, world.Get<WeaponInventory>(player).ActiveSlot);
            Assert.Equal(WeaponCombatSystem.MeleeCooldownSeconds, world.Get<WeaponInventory>(player).FireCooldown, 3);
            Assert.Equal(12, world.Get<WeaponInventory>(player).Ammo0);
            Assert.Contains(world.FrameEvents, e => e.Type == CombatEventType.MeleeSwing);
            Assert.DoesNotContain(world.FrameEvents, e => e.Type == CombatEventType.ShotFired);
            Assert.Equal(50f - WeaponCombatSystem.MeleeDamage, world.Get<HealthData>(closeWalker).Current, 2);
            Assert.True(Vec2.Distance(closeStart, world.Get<Transform2D>(closeWalker).Position) >= 0.30f);

            // Distant walker (outside 10-tile visual radius, inside 16-tile gunshot radius) ignores silent melee.
            mutantSys.Update(world, dt);
            Assert.False(world.Get<MutantAI>(distantWalker).HasInvestigateTarget);
        }

        [Fact]
        public void WeaponCombatSystem_HuntingRifleOneShotsWalkerAndUsesSlot3()
        {
            WorldCollision collision = CreateFlatOpenWorldCollision(out _, out Vec2 spawnPos);
            var spatial = new SpatialIndexSystem();
            var weaponSys = new WeaponCombatSystem(collision);
            var projSys = new ProjectileSystem(collision, pvpEnabled: false);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            WeaponDef hr = WeaponCatalog.Get(WeaponCatalog.SlotHuntingRifle);
            Assert.Equal(75f, hr.Damage);
            Assert.Equal(28f, hr.ProjectileSpeed);
            Assert.Equal(5, hr.MagSize);
            Assert.False(hr.Automatic);

            Vec2 aimDir = -spawnPos.Normalized;
            Entity player = SpawnTestPlayer(world, spawnPos, 1u);
            Entity walker = SpawnTestMutant(world, MutantKind.Walker, spawnPos + (aimDir * 3.0f));

            world.Get<SurvivorInventory>(player).UnlockWeapon(WeaponCatalog.SlotHuntingRifle);
            ref PlayerInputState inp = ref world.Get<PlayerInputState>(player);
            inp.RequestedWeaponSlot = (sbyte)WeaponCatalog.SlotHuntingRifle;
            inp.AimDirection = aimDir;
            inp.ActionFlags = ActionFlags.Fire;

            spatial.Update(world, dt);
            weaponSys.Update(world, dt);
            Assert.Equal(4, world.Get<WeaponInventory>(player).Ammo3);

            bool killed = false;
            for (int t = 0; t < 15; t++)
            {
                world.ClearFrameEvents();
                spatial.Update(world, dt);
                projSys.Update(world, dt);
                world.FlushDestroyed();
                if (world.FrameEvents.Any(e => e.Type == CombatEventType.EntityDied))
                {
                    killed = true;
                    break;
                }
            }

            Assert.True(killed);
            Assert.True(world.Get<MutantAI>(walker).IsDead);
        }

        [Fact]
        public void MutantAISystem_GunshotNoiseAlertRunnerBurstSprintAndBleeding()
        {
            var cfg = new WorldConfig(2026, 16, 16);
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);
            var spatial = new SpatialIndexSystem();
            var weaponSys = new WeaponCombatSystem(collision);
            var mutantSys = new MutantAISystem(collision);
            var world = new EcsWorld(isServer: true, rngSeed: 42);
            const float dt = 0.05f;

            var openTiles = new TileData[cfg.ChunkSize * cfg.ChunkSize];
            for (int i = 0; i < openTiles.Length; i++)
            {
                openTiles[i] = new TileData(BiomeType.CoastalBeach, TileType.Sand, TileFlags.None, 0);
            }
            collision.PreloadChunk(new WorldChunk(8, 8, cfg.ChunkSize, 0, 0, openTiles, Array.Empty<StaticPropPlacement>(), Array.Empty<ChunkSpawnAnchor>()));
            collision.PreloadChunk(new WorldChunk(9, 8, cfg.ChunkSize, 16, 0, openTiles, Array.Empty<StaticPropPlacement>(), Array.Empty<ChunkSpawnAnchor>()));

            MutantAI.GetStats(MutantKind.Walker, out float wHp, out _, out float wSpd, out float wAggro, out float wDmg, out float wRad);
            MutantAI.GetStats(MutantKind.Runner, out float rHp, out _, out float rSpd, out float rAggro, out float rDmg, out float rRad);
            MutantAI.GetStats(MutantKind.MilitaryZombie, out float mHp, out _, out float mSpd, out float mAggro, out float mDmg, out float mRad);
            MutantAI.GetStats(MutantKind.IrradiatedBrute, out float bHp, out _, out float bSpd, out float bAggro, out float bDmg, out float bRad);

            Assert.Equal(50f, wHp); Assert.Equal(1.10f, wSpd); Assert.Equal(8.5f, wAggro); Assert.Equal(7f, wDmg); Assert.Equal(0f, wRad);
            Assert.Equal(35f, rHp); Assert.Equal(1.85f, rSpd); Assert.Equal(10f, rAggro); Assert.Equal(6f, rDmg); Assert.Equal(0f, rRad);
            Assert.Equal(95f, mHp); Assert.Equal(1.30f, mSpd); Assert.Equal(9.5f, mAggro); Assert.Equal(11f, mDmg); Assert.Equal(0f, mRad);
            Assert.Equal(165f, bHp); Assert.Equal(1.15f, bSpd); Assert.Equal(10f, bAggro); Assert.Equal(16f, bDmg); Assert.Equal(12f, bRad);
            Assert.Equal(0.90f, MutantAI.GetPatrolSpeed(MutantKind.Runner));

            // Keep all enemy speeds below player stealth speed and attack cooldowns generous.
            Assert.True(wSpd < PlayerMovementSystem.StealthMoveSpeed);
            Assert.True(rSpd < PlayerMovementSystem.StealthMoveSpeed);
            Assert.True(mSpd < PlayerMovementSystem.StealthMoveSpeed);
            Assert.True(bSpd < PlayerMovementSystem.StealthMoveSpeed);
            Assert.True(MutantAI.GetAttackCooldown(MutantKind.Walker) >= 2.0f);
            Assert.True(MutantAI.GetAttackCooldown(MutantKind.Runner) >= 1.85f);
            Assert.True(MutantAI.GetAttackCooldown(MutantKind.MilitaryZombie) >= 2.1f);
            Assert.True(MutantAI.GetAttackCooldown(MutantKind.IrradiatedBrute) >= 2.4f);

            // Place a Runner outside visual aggro (10) but inside gunshot alert radius (16).
            Entity player = SpawnTestPlayer(world, new Vec2(4f, 8f), 1u);
            Entity runner = SpawnTestMutant(world, MutantKind.Runner, new Vec2(16.5f, 8f));
            Vec2 runnerStart = world.Get<Transform2D>(runner).Position;

            world.Get<PlayerInputState>(player).AimDirection = Vec2.Right;
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.Fire;
            spatial.Update(world, dt);
            weaponSys.Update(world, dt);
            mutantSys.Update(world, dt);

            Assert.True(world.Get<MutantAI>(runner).HasInvestigateTarget);
            float sprintDist = Vec2.Distance(runnerStart, world.Get<Transform2D>(runner).Position);
            Assert.Equal(1.85f * dt, sprintDist, 2);

            Entity brute = SpawnTestMutant(world, MutantKind.IrradiatedBrute, new Vec2(4.6f, 8f));
            world.Get<MutantAI>(brute).BleedChance = 1.0f;
            world.Get<SurvivorVitals>(player).Radiation = 5f;
            world.ClearFrameEvents();
            spatial.Update(world, dt);
            mutantSys.Update(world, dt);

            SurvivorVitals vitals = world.Get<SurvivorVitals>(player);
            Assert.Equal(100f - 16f, vitals.Health, 2);
            Assert.Equal(17f, vitals.Radiation, 2);
            Assert.True(vitals.IsBleeding);
            Assert.True(vitals.IsIrradiated);
        }

        [Fact]
        public void SurvivalVitalsSystem_BleedingQuickUseConsumablesTimeOfDayAndRespawn()
        {
            var gen = new WorldGenerator(WorldConfig.Default);
            Vec2[] spawns = gen.GetPlayerSpawnPoints(16);
            var vitalsSys = new SurvivalVitalsSystem(gen, spawns);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.5f;

            Assert.Equal(EcsWorld.InitialWorldTimeOfDay, world.WorldTimeOfDay, 4);

            Entity player = SpawnTestPlayer(world, spawns[0], 1u);
            SurvivorInventory starter = world.Get<SurvivorInventory>(player);
            Assert.Equal(2, starter.Bandages);
            Assert.Equal(2, starter.WaterBottles);
            Assert.Equal(2, starter.Rations);

            ref SurvivorVitals v = ref world.Get<SurvivorVitals>(player);
            v.StatusFlags |= SurvivorStatusFlags.Bleeding;
            v.Radiation = 10f;
            vitalsSys.Update(world, dt);

            Assert.Equal(100f - (SurvivalVitalsSystem.BleedingDamagePerSec * dt), world.Get<SurvivorVitals>(player).Health, 3);
            Assert.Equal(100f - (SurvivalVitalsSystem.HungerDrainPerSec * dt), world.Get<SurvivorVitals>(player).Hunger, 3);
            Assert.Equal(100f - (SurvivalVitalsSystem.ThirstDrainPerSec * dt), world.Get<SurvivorVitals>(player).Thirst, 3);
            Assert.Equal(10f - (SurvivalVitalsSystem.SafeAirRadDecayPerSec * dt), world.Get<SurvivorVitals>(player).Radiation, 3);
            Assert.True(world.WorldTimeOfDay > EcsWorld.InitialWorldTimeOfDay);

            world.Get<SurvivorVitals>(player).Health = 60f;
            world.Get<PlayerInputState>(player).QuickUseSlot = QuickUseSlot.Bandage;
            world.ClearFrameEvents();
            vitalsSys.Update(world, 0.1f);
            Assert.False(world.Get<SurvivorVitals>(player).IsBleeding);
            Assert.Equal(75f, world.Get<SurvivorVitals>(player).Health, 2);
            Assert.Equal(1, world.Get<SurvivorInventory>(player).Bandages);
            Assert.Contains(world.FrameEvents, e => e.Type == CombatEventType.ItemUsed && e.SubType == QuickUseSlot.Bandage);

            world.Get<SurvivorInventory>(player).Medkits = 1;
            world.Get<SurvivorVitals>(player).Health = 30f;
            world.Get<SurvivorVitals>(player).StatusFlags |= SurvivorStatusFlags.Bleeding;
            world.Get<PlayerInputState>(player).QuickUseSlot = QuickUseSlot.Medkit;
            vitalsSys.Update(world, 0.1f);
            Assert.False(world.Get<SurvivorVitals>(player).IsBleeding);
            Assert.Equal(85f, world.Get<SurvivorVitals>(player).Health, 2);
            Assert.Equal(0, world.Get<SurvivorInventory>(player).Medkits);

            world.Get<SurvivorVitals>(player).Hunger = 40f;
            world.Get<SurvivorVitals>(player).Health = 80f;
            world.Get<PlayerInputState>(player).QuickUseSlot = QuickUseSlot.Ration;
            vitalsSys.Update(world, 0.05f);
            Assert.InRange(world.Get<SurvivorVitals>(player).Hunger, 84.9f, 85.1f);
            Assert.Equal(85f, world.Get<SurvivorVitals>(player).Health, 2);
            Assert.Equal(1, world.Get<SurvivorInventory>(player).Rations);

            world.Get<SurvivorVitals>(player).Thirst = 30f;
            world.Get<SurvivorVitals>(player).Stamina = 50f;
            world.Get<PlayerInputState>(player).QuickUseSlot = QuickUseSlot.Water;
            vitalsSys.Update(world, 0.05f);
            Assert.InRange(world.Get<SurvivorVitals>(player).Thirst, 79.9f, 80.1f);
            Assert.Equal(65f, world.Get<SurvivorVitals>(player).Stamina, 2);
            Assert.Equal(1, world.Get<SurvivorInventory>(player).WaterBottles);

            world.Get<SurvivorInventory>(player).AntiRads = 1;
            world.Get<SurvivorVitals>(player).Radiation = 60f;
            world.Get<PlayerInputState>(player).QuickUseSlot = QuickUseSlot.AntiRad;
            vitalsSys.Update(world, 0.05f);
            Assert.InRange(world.Get<SurvivorVitals>(player).Radiation, 14.5f, 15.1f);
            Assert.Equal(0, world.Get<SurvivorInventory>(player).AntiRads);

            // Lethal radiation at central crater should trigger coastal respawn with starter kit.
            world.Get<Transform2D>(player).Position = Vec2.Zero;
            Assert.True(gen.GetRadiationRateAt(0f, 0f) >= 5.0f);

            bool died = false;
            for (int i = 0; i < 60; i++)
            {
                world.ClearFrameEvents();
                vitalsSys.Update(world, dt);
                if (world.FrameEvents.Any(e => e.Type == CombatEventType.EntityDied))
                {
                    died = true;
                    break;
                }
            }
            Assert.True(died);
            Assert.Equal(SurvivorRunState.Dead, world.Get<SurvivorVitals>(player).RunState);

            bool respawned = false;
            for (int i = 0; i < 15; i++)
            {
                world.ClearFrameEvents();
                vitalsSys.Update(world, dt);
                if (world.FrameEvents.Any(e => e.Type == CombatEventType.PlayerRespawned))
                {
                    respawned = true;
                    break;
                }
            }

            Assert.True(respawned);
            SurvivorVitals reborn = world.Get<SurvivorVitals>(player);
            Assert.Equal(SurvivorRunState.Alive, reborn.RunState);
            Assert.Equal(100f, reborn.Health);
            Assert.Equal(100f, reborn.Stamina);
            Assert.Equal(0f, reborn.Radiation);
            Assert.Equal(SurvivorStatusFlags.None, reborn.StatusFlags);
            Assert.True(world.Get<SurvivorInventory>(player).Bandages >= 1);
            Assert.True(world.Get<SurvivorInventory>(player).WaterBottles >= 1);
            Assert.True(world.Get<SurvivorInventory>(player).Rations >= 1);
            Vec2 respawnPos = world.Get<Transform2D>(player).Position;
            Assert.Equal(BiomeType.CoastalBeach, gen.GetBiomeAt(respawnPos.X, respawnPos.Y));
        }

        [Fact]
        public void LootAndPickupSystem_StoresInBackpackAutoConsumesWhenFullAndRespawns()
        {
            var spatial = new SpatialIndexSystem();
            var lootSys = new LootAndPickupSystem();
            var world = new EcsWorld(isServer: true);
            const float dt = 0.5f;

            Vec2 pos = new Vec2(10f, 10f);
            Entity player = SpawnTestPlayer(world, pos, 1u);

            Entity crate = SpawnLoot(world, LootKind.ResourceCrate, 0, 2, pos);
            Entity riflePickup = SpawnLoot(world, LootKind.WeaponPickup, WeaponCatalog.SlotHuntingRifle, 1, pos);
            Entity bandage = SpawnLoot(world, LootKind.Bandage, 0, 1, pos);
            Entity medkit = SpawnLoot(world, LootKind.Medkit, 0, 1, pos);
            Entity ration = SpawnLoot(world, LootKind.Ration, 0, 1, pos);
            Entity water = SpawnLoot(world, LootKind.WaterBottle, 0, 1, pos);
            Entity antiRad = SpawnLoot(world, LootKind.AntiRad, 0, 1, pos);

            spatial.Update(world, dt);
            lootSys.Update(world, dt);

            SurvivorInventory inv = world.Get<SurvivorInventory>(player);
            Assert.Equal(2, inv.ResourcesCollected);
            Assert.True(inv.HasWeapon(WeaponCatalog.SlotHuntingRifle));
            Assert.Equal((sbyte)WeaponCatalog.SlotHuntingRifle, world.Get<WeaponInventory>(player).ActiveSlot);
            Assert.Equal(3, inv.Bandages);
            Assert.Equal(2, inv.Medkits);
            Assert.Equal(3, inv.Rations);
            Assert.Equal(3, inv.WaterBottles);
            Assert.Equal(2, inv.AntiRads);
            Assert.Equal(7, world.FrameEvents.Count(e => e.Type == CombatEventType.PickupCollected));

            // Auto-consume when backpack is at carry cap and the stat is low.
            ref SurvivorInventory fullInv = ref world.Get<SurvivorInventory>(player);
            fullInv.Bandages = SurvivorInventory.MaxCarryPerItem;
            fullInv.WaterBottles = SurvivorInventory.MaxCarryPerItem;
            ref SurvivorVitals lowV = ref world.Get<SurvivorVitals>(player);
            lowV.Health = 50f;
            lowV.StatusFlags |= SurvivorStatusFlags.Bleeding;
            lowV.Thirst = 30f;

            Entity extraBandage = SpawnLoot(world, LootKind.Bandage, 0, 1, pos);
            Entity extraWater = SpawnLoot(world, LootKind.WaterBottle, 0, 1, pos);
            lootSys.Update(world, dt);

            Assert.False(world.Get<LootItem>(extraBandage).IsAvailable);
            Assert.False(world.Get<LootItem>(extraWater).IsAvailable);
            Assert.False(world.Get<SurvivorVitals>(player).IsBleeding);
            Assert.Equal(65f, world.Get<SurvivorVitals>(player).Health, 2);
            Assert.Equal(80f, world.Get<SurvivorVitals>(player).Thirst, 2);

            // Weapon pickups respawn in 6s; crates and consumables take 30s.
            world.Get<Transform2D>(player).Position = new Vec2(50f, 50f);
            spatial.Update(world, dt);

            for (int i = 0; i < 12; i++)
            {
                lootSys.Update(world, dt);
            }

            Assert.True(world.Get<LootItem>(riflePickup).IsAvailable);
            Assert.False(world.Get<LootItem>(crate).IsAvailable);

            for (int i = 0; i < 48; i++)
            {
                lootSys.Update(world, dt);
            }

            Assert.True(world.Get<LootItem>(crate).IsAvailable);
            Assert.True(world.Get<LootItem>(bandage).IsAvailable);
            Assert.True(world.Get<LootItem>(medkit).IsAvailable);
            Assert.True(world.Get<LootItem>(ration).IsAvailable);
            Assert.True(world.Get<LootItem>(water).IsAvailable);
            Assert.True(world.Get<LootItem>(antiRad).IsAvailable);
        }

        [Fact]
        public void MutantAISystem_ObstacleAvoidanceAndDeadMutantRespawn()
        {
            var cfg = new WorldConfig(2026, 16, 16);
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);
            var spatial = new SpatialIndexSystem();
            var mutantSys = new MutantAISystem(collision);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            var tiles = new TileData[cfg.ChunkSize * cfg.ChunkSize];
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new TileData(BiomeType.CoastalBeach, TileType.Sand, TileFlags.None, 0);
            }

            var barrierProp = new StaticPropPlacement(
                PropKind.AbandonedShack,
                new Vec2(8.0f, 8.0f),
                new Vec2(0.8f, 1.4f),
                Vec2.Zero,
                isSolid: true,
                hasCanopy: false);

            var customChunk = new WorldChunk(
                8, 8, cfg.ChunkSize, 0, 0,
                tiles,
                new StaticPropPlacement[] { barrierProp },
                Array.Empty<ChunkSpawnAnchor>());
            collision.PreloadChunk(customChunk);

            Entity player = SpawnTestPlayer(world, new Vec2(10.5f, 8.0f), 1u);
            Entity zombie = SpawnTestMutant(world, MutantKind.MilitaryZombie, new Vec2(6.0f, 8.0f));

            bool avoided = false;
            float maxLateralDeviation = 0f;
            for (int tick = 0; tick < 130; tick++)
            {
                spatial.Update(world, dt);
                mutantSys.Update(world, dt);
                if (world.Get<MutantAI>(zombie).AvoidTimer > 0f)
                {
                    avoided = true;
                }

                float dev = MathF.Abs(world.Get<Transform2D>(zombie).Position.Y - 8.0f);
                if (dev > maxLateralDeviation)
                {
                    maxLateralDeviation = dev;
                }
            }

            Assert.True(avoided);
            Assert.True(maxLateralDeviation > 0.5f);
            Assert.True(world.Get<Transform2D>(zombie).Position.X > 8.8f);

            ref MutantAI ai = ref world.Get<MutantAI>(zombie);
            ai.IsDead = true;
            ai.RespawnTimer = 12.0f;
            world.Get<HealthData>(zombie).Current = 0f;

            for (int tick = 0; tick < 250; tick++)
            {
                mutantSys.Update(world, dt);
            }

            Assert.False(world.Get<MutantAI>(zombie).IsDead);
            Assert.Equal(world.Get<HealthData>(zombie).Max, world.Get<HealthData>(zombie).Current);
        }

        [Fact]
        public void WeaponCombatSystem_LockedSlotRejectedAndAutomaticRifleFiresWhileHeld()
        {
            var world = new EcsWorld(isServer: true);
            var weaponSys = new WeaponCombatSystem();
            const float dt = 0.05f;

            Entity player = SpawnTestPlayer(world, new Vec2(10f, 10f), 1u);

            world.Get<PlayerInputState>(player).RequestedWeaponSlot = (sbyte)WeaponCatalog.SlotRifle;
            weaponSys.Update(world, dt);
            Assert.Equal((sbyte)WeaponCatalog.SlotPistol, world.Get<WeaponInventory>(player).ActiveSlot);

            world.Get<SurvivorInventory>(player).UnlockWeapon(WeaponCatalog.SlotRifle);
            world.Get<PlayerInputState>(player).RequestedWeaponSlot = (sbyte)WeaponCatalog.SlotRifle;
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.Fire;

            for (int tick = 0; tick < 20; tick++)
            {
                weaponSys.Update(world, dt);
            }

            int shotsFired = 24 - world.Get<WeaponInventory>(player).Ammo2;
            Assert.InRange(shotsFired, 6, 9);
            Assert.Equal(shotsFired, world.GetStore<ProjectileData>().Count);
        }

        [Fact]
        public void ProjectileSystem_PvpEnabledDamagesOtherPlayerNotSelf()
        {
            WorldCollision collision = CreateFlatOpenWorldCollision(out _, out Vec2 spawnPos);
            var spatial = new SpatialIndexSystem();
            var weaponSys = new WeaponCombatSystem(collision, pvpEnabled: true);
            var projSys = new ProjectileSystem(collision, pvpEnabled: true);
            var world = new EcsWorld(isServer: true);
            const float dt = 0.05f;

            Vec2 inward = -spawnPos.Normalized;
            Entity shooter = SpawnTestPlayer(world, spawnPos, 1u);
            Entity victim = SpawnTestPlayer(world, spawnPos + (inward * 1.8f), 2u);

            ref PlayerInputState sIn = ref world.Get<PlayerInputState>(shooter);
            sIn.AimDirection = inward;
            sIn.ActionFlags = ActionFlags.Fire;
            weaponSys.Update(world, dt);

            for (int tick = 0; tick < 15; tick++)
            {
                spatial.Update(world, dt);
                projSys.Update(world, dt);
                world.FlushDestroyed();
            }

            Assert.Equal(100f, world.Get<SurvivorVitals>(shooter).Health);
            Assert.Equal(75f, world.Get<SurvivorVitals>(victim).Health, 2);
        }

        [Fact]
        public void Stealth_HalvesSpeedCancelsSprintAndShrinksMutantDetection()
        {
            var cfg = new WorldConfig(2026, 16, 16);
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);
            var spatial = new SpatialIndexSystem();
            var movement = new PlayerMovementSystem(collision);
            var mutantSys = new MutantAISystem(collision);
            var world = new EcsWorld(isServer: true, rngSeed: 77);
            const float dt = 0.05f;

            var openTiles = new TileData[cfg.ChunkSize * cfg.ChunkSize];
            for (int i = 0; i < openTiles.Length; i++)
            {
                openTiles[i] = new TileData(BiomeType.CoastalBeach, TileType.Sand, TileFlags.None, 0);
            }
            collision.PreloadChunk(new WorldChunk(8, 8, cfg.ChunkSize, 0, 0, openTiles, Array.Empty<StaticPropPlacement>(), Array.Empty<ChunkSpawnAnchor>()));

            Vec2 start = new Vec2(3f, 8f);
            Entity player = SpawnTestPlayer(world, start, 1u);

            // Holding Stealth takes priority over Sprint, halves movement speed, and does not drain stamina.
            ref PlayerInputState inp = ref world.Get<PlayerInputState>(player);
            inp.MoveInput = new Vec2(1f, 0f);
            inp.ActionFlags = ActionFlags.Stealth | ActionFlags.Sprint;

            movement.Update(world, dt);

            float moved = Vec2.Distance(start, world.Get<Transform2D>(player).Position);
            float expectedStealthStep = PlayerMovementSystem.StealthMoveSpeed * dt;
            Assert.InRange(moved, expectedStealthStep - 0.001f, expectedStealthStep + 0.001f);
            Assert.True(world.Get<SurvivorVitals>(player).IsStealth);
            Assert.False(world.Get<SurvivorVitals>(player).IsSprinting);
            Assert.Equal(100f, world.Get<SurvivorVitals>(player).Stamina, 3);

            // Walker normal aggro is 10 tiles, stealth shrinks it to 4.2 tiles; at 6.5 tiles it stays unaware.
            Vec2 playerPos = world.Get<Transform2D>(player).Position;
            Entity walker = SpawnTestMutant(world, MutantKind.Walker, playerPos + new Vec2(6.5f, 0f));
            ref MutantAI walkerAi = ref world.Get<MutantAI>(walker);
            walkerAi.PatrolWaitTimer = 5.0f;
            Vec2 walkerBefore = world.Get<Transform2D>(walker).Position;

            spatial.Update(world, dt);
            mutantSys.Update(world, dt);
            Assert.Equal(walkerBefore.X, world.Get<Transform2D>(walker).Position.X, 4);

            // Standing up (leaving stealth) makes the same Walker detect and chase immediately.
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.None;
            movement.Update(world, dt);
            spatial.Update(world, dt);
            mutantSys.Update(world, dt);
            Assert.True(world.Get<Transform2D>(walker).Position.X < walkerBefore.X);
        }

        [Fact]
        public void Stealth_BehindTreeBlocksMutantSightEvenAtCloseRange()
        {
            var cfg = new WorldConfig(2026, 16, 16);
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);
            var spatial = new SpatialIndexSystem();
            var movement = new PlayerMovementSystem(collision);
            var mutantSys = new MutantAISystem(collision);
            var world = new EcsWorld(isServer: true, rngSeed: 99);
            const float dt = 0.05f;

            var tiles = new TileData[cfg.ChunkSize * cfg.ChunkSize];
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new TileData(BiomeType.CoastalGrass, TileType.CoastalGrass, TileFlags.None, 0);
            }

            var pineTree = new StaticPropPlacement(
                PropKind.CoastalPine,
                new Vec2(8.0f, 8.0f),
                new Vec2(0.28f, 0.24f),
                new Vec2(0f, -0.35f),
                isSolid: true,
                hasCanopy: true);

            collision.PreloadChunk(new WorldChunk(
                8, 8, cfg.ChunkSize, 0, 0, tiles,
                new StaticPropPlacement[] { pineTree },
                Array.Empty<ChunkSpawnAnchor>()));

            Vec2 runnerPos = new Vec2(5.5f, 8.0f);
            Vec2 behindTreePos = new Vec2(9.1f, 8.2f);

            Entity player = SpawnTestPlayer(world, behindTreePos, 1u);
            Entity runner = SpawnTestMutant(world, MutantKind.Runner, runnerPos);
            world.Get<MutantAI>(runner).PatrolWaitTimer = 10.0f;

            Assert.True(collision.IsConcealedByCover(behindTreePos));
            Assert.True(collision.IsLineBlockedByCover(runnerPos, behindTreePos));

            // Holding Shift behind the tree hides the player from the nearby Runner.
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.Stealth;
            for (int tick = 0; tick < 10; tick++)
            {
                movement.Update(world, dt);
                spatial.Update(world, dt);
                mutantSys.Update(world, dt);
            }

            Assert.Equal(runnerPos.X, world.Get<Transform2D>(runner).Position.X, 4);

            // Releasing Shift lets the Runner spot and start moving toward the player.
            world.Get<PlayerInputState>(player).ActionFlags = ActionFlags.None;
            movement.Update(world, dt);
            spatial.Update(world, dt);
            mutantSys.Update(world, dt);
            Assert.True(world.Get<Transform2D>(runner).Position.X > runnerPos.X);
        }

        [Fact]
        public void MutantAISystem_KillMilestonesPauseRespawnsWithBreatherCooldown()
        {
            var cfg = new WorldConfig(2026, 16, 16);
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);
            var mutantSys = new MutantAISystem(collision);
            var world = new EcsWorld(isServer: true, rngSeed: 123);
            const float dt = 0.5f;

            Assert.True(ProjectileSystem.MutantRespawnSeconds >= 40.0f);
            Assert.Equal(0f, MutantAISystem.GetBreatherCooldownSeconds(4));
            Assert.Equal(25f, MutantAISystem.GetBreatherCooldownSeconds(5));
            Assert.Equal(40f, MutantAISystem.GetBreatherCooldownSeconds(10));
            Assert.Equal(70f, MutantAISystem.GetBreatherCooldownSeconds(20));

            var tiles = new TileData[cfg.ChunkSize * cfg.ChunkSize];
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new TileData(BiomeType.CoastalBeach, TileType.Sand, TileFlags.None, 0);
            }
            collision.PreloadChunk(new WorldChunk(8, 8, cfg.ChunkSize, 0, 0, tiles, Array.Empty<StaticPropPlacement>(), Array.Empty<ChunkSpawnAnchor>()));

            Vec2 zonePos = new Vec2(8.0f, 8.0f);
            Entity deadMutant = SpawnTestMutant(world, MutantKind.Walker, zonePos);
            ref MutantAI ai = ref world.Get<MutantAI>(deadMutant);
            ai.IsDead = true;
            ai.RespawnTimer = 1.0f;

            // Simulate 5 mutant kills in the area to trigger the breather cooldown (25s).
            for (int k = 0; k < 5; k++)
            {
                world.FrameEvents.Add(new CombatEvent
                {
                    Type = CombatEventType.EntityDied,
                    SourceNetId = 1u,
                    TargetNetId = (uint)(100 + k),
                    Position = zonePos,
                    SubType = (byte)EntityKind.Mutant
                });
            }

            mutantSys.Update(world, dt);
            world.ClearFrameEvents();

            Assert.Equal(5, mutantSys.RecentKillCount);
            Assert.Equal(1, mutantSys.ActiveBreatherZoneCount);

            // During the 25s breather window, the dead mutant stays dead instead of immediately respawning.
            for (int i = 0; i < 40; i++) // 20s elapsed
            {
                mutantSys.Update(world, dt);
            }
            Assert.True(world.Get<MutantAI>(deadMutant).IsDead);

            // After the breather expires, the remaining 1.0s respawn timer completes normally.
            for (int i = 0; i < 20; i++) // +10s elapsed (30s total)
            {
                mutantSys.Update(world, dt);
            }
            Assert.False(world.Get<MutantAI>(deadMutant).IsDead);
            Assert.Equal(0, mutantSys.ActiveBreatherZoneCount);
        }

        private static Entity SpawnLoot(EcsWorld world, LootKind kind, byte subType, int amount, Vec2 pos)
        {
            Entity e = world.CreateEntity();
            uint netId = world.AllocateNetworkId();
            world.RegisterNetworkEntity(netId, e);

            world.Set(e, new NetworkIdentity(netId, EntityKind.Loot, (byte)kind, true));
            world.Set(e, new Transform2D(pos));
            world.Set(e, new Collider2DData(0.55f, false, true));
            world.Set(e, LootItem.Create(kind, subType, amount));
            return e;
        }
    }
}
