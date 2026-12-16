#if !DH_WEBGL_THIN_CLIENT
using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Shared.Systems
{
    public sealed class WeaponCombatSystem : IEcsSystem
    {
        public const float MuzzleOffset = 0.55f;
        public const float ReloadCooldownSeconds = 0.55f;
        public const float ProjectileColliderRadius = 0.14f;

        public const float MeleeCooldownSeconds = 0.55f;
        public const float MeleeRange = 1.6f;
        public const float MeleeDamage = 32.0f;
        public const float MeleeKnockbackDistance = 0.45f;
        public const float MeleeArcMinDot = 0.25f;
        public const byte MeleeHitSubType = 255;

        private readonly WorldCollision _collision;
        private readonly bool _pvpEnabled;
        private readonly List<int> _queryBuffer = new List<int>(32);

        public WeaponCombatSystem(WorldCollision collision = null, bool pvpEnabled = false)
        {
            _collision = collision;
            _pvpEnabled = pvpEnabled;
        }

        public void Update(EcsWorld world, float dt)
        {
            ComponentStore<PlayerTag> players = world.GetStore<PlayerTag>();
            ReadOnlySpan<int> playerIds = players.DenseEntityIds;

            for (int i = 0; i < playerIds.Length; i++)
            {
                Entity player = world.GetEntityById(playerIds[i]);
                if (!player.IsValid ||
                    !world.Has<WeaponInventory>(player) ||
                    !world.Has<PlayerInputState>(player) ||
                    !world.Has<Transform2D>(player))
                {
                    continue;
                }

                if (world.TryGet(player, out SurvivorVitals vitals) && !vitals.IsAlive)
                {
                    continue;
                }

                UpdatePlayerCombat(world, player, dt);
            }
        }

        private void UpdatePlayerCombat(EcsWorld world, Entity player, float dt)
        {
            ref WeaponInventory weapons = ref world.Get<WeaponInventory>(player);
            ref PlayerInputState input = ref world.Get<PlayerInputState>(player);
            Transform2D transform = world.Get<Transform2D>(player);
            SurvivorInventory inventory = world.TryGet(player, out SurvivorInventory inv)
                ? inv
                : SurvivorInventory.CreateDefault();
            uint playerNetId = world.TryGet(player, out NetworkIdentity netId) ? netId.NetId : 0u;

            ApplyWeaponSwitchRequest(ref weapons, ref input, inventory);

            if (weapons.FireCooldown > 0f)
            {
                weapons.FireCooldown = MathF.Max(0f, weapons.FireCooldown - dt);
            }

            bool wantsFire = (input.ActionFlags & ActionFlags.Fire) != 0;
            bool wantsReload = (input.ActionFlags & ActionFlags.Reload) != 0;
            if (!wantsFire)
            {
                weapons.TriggerWasHeld = false;
            }

            Vec2 aimDir = ResolveAimDirection(world, player, in input);

            // Slot -1 is always the silent melee weapon.
            if (weapons.ActiveSlot == PlayerInputState.WeaponSlotUnarmed)
            {
                if (wantsFire && !weapons.TriggerWasHeld && weapons.FireCooldown <= 0f)
                {
                    weapons.FireCooldown = MeleeCooldownSeconds;
                    weapons.TriggerWasHeld = true;
                    PerformMeleeStrike(world, player, playerNetId, transform.Position, aimDir);
                }

                return;
            }

            if (weapons.ActiveSlot < 0 || !WeaponCatalog.TryGet(weapons.ActiveSlot, out WeaponDef weaponDef))
            {
                return;
            }

            if (wantsReload && weapons.FireCooldown <= 0f)
            {
                if (TryReload(ref weapons, weaponDef, world, playerNetId, transform.Position))
                {
                    return;
                }
            }

            if (!CanFireWeapon(in weapons, in weaponDef, wantsFire))
            {
                return;
            }

            ushort currentAmmo = weapons.GetAmmo(weaponDef.Slot);
            if (currentAmmo == 0)
            {
                TryReload(ref weapons, weaponDef, world, playerNetId, transform.Position);
                return;
            }

            FireWeapon(world, ref weapons, in weaponDef, playerNetId, transform.Position, aimDir, currentAmmo);
        }

        private static void ApplyWeaponSwitchRequest(
            ref WeaponInventory weapons,
            ref PlayerInputState input,
            SurvivorInventory inventory)
        {
            if (input.RequestedWeaponSlot == PlayerInputState.WeaponSlotNoChange)
            {
                return;
            }

            sbyte requested = input.RequestedWeaponSlot;
            if (requested == PlayerInputState.WeaponSlotUnarmed)
            {
                weapons.ActiveSlot = PlayerInputState.WeaponSlotUnarmed;
            }
            else if (requested >= 0 && requested < WeaponCatalog.Count && inventory.HasWeapon(requested))
            {
                weapons.ActiveSlot = requested;
            }

            input.RequestedWeaponSlot = PlayerInputState.WeaponSlotNoChange;
        }

        private static Vec2 ResolveAimDirection(EcsWorld world, Entity player, in PlayerInputState input)
        {
            if (input.AimDirection.SqrMagnitude > 1e-4f)
            {
                return input.AimDirection.Normalized;
            }

            if (world.TryGet(player, out FacingState facing) && facing.AimDirection.SqrMagnitude > 1e-4f)
            {
                return facing.AimDirection.Normalized;
            }

            return Vec2.Right;
        }

        private static bool CanFireWeapon(in WeaponInventory weapons, in WeaponDef def, bool wantsFire)
        {
            if (!wantsFire)
            {
                return false;
            }

            if (!def.Automatic && weapons.TriggerWasHeld)
            {
                return false;
            }

            return weapons.FireCooldown <= 0f;
        }

        private static void FireWeapon(
            EcsWorld world,
            ref WeaponInventory weapons,
            in WeaponDef def,
            uint playerNetId,
            Vec2 playerPos,
            Vec2 aimDir,
            ushort currentAmmo)
        {
            ushort ammoAfter = (ushort)(currentAmmo - 1);
            weapons.SetAmmo(def.Slot, ammoAfter);
            weapons.FireCooldown = def.CooldownSeconds;
            weapons.TriggerWasHeld = true;

            Vec2 muzzlePos = playerPos + (aimDir * MuzzleOffset);
            float spreadRad = def.SpreadDeg * (MathF.PI / 180f);

            for (int p = 0; p < def.Pellets; p++)
            {
                float offsetAngle = ComputePelletSpreadAngle(world, def.Pellets, p, spreadRad);
                Vec2 pelletDir = aimDir.Rotate(offsetAngle).Normalized;
                SpawnProjectile(world, playerNetId, muzzlePos, pelletDir, def);
            }

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.ShotFired,
                SourceNetId = playerNetId,
                TargetNetId = 0u,
                Position = muzzlePos,
                Direction = aimDir,
                SubType = def.Slot,
                Value = (short)ammoAfter
            });
        }

        private static float ComputePelletSpreadAngle(EcsWorld world, int pelletCount, int pelletIndex, float spreadRad)
        {
            if (pelletCount <= 1)
            {
                return (world.Rng.NextFloat() - 0.5f) * spreadRad;
            }

            float t = (float)pelletIndex / (pelletCount - 1) - 0.5f;
            float jitter = (world.Rng.NextFloat() - 0.5f) * (spreadRad * 0.25f);
            return (t * spreadRad) + jitter;
        }

        private void PerformMeleeStrike(EcsWorld world, Entity attacker, uint attackerNetId, Vec2 origin, Vec2 aimDir)
        {
            // MeleeSwing is silent and does not alert distant mutants.
            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.MeleeSwing,
                SourceNetId = attackerNetId,
                TargetNetId = 0u,
                Position = origin + (aimDir * 0.65f),
                Direction = aimDir,
                SubType = 0,
                Value = (short)MathF.Round(MeleeDamage)
            });

            world.SpatialGrid.QueryRadius(origin, MeleeRange + 0.65f, _queryBuffer);
            for (int q = 0; q < _queryBuffer.Count; q++)
            {
                int candidateId = _queryBuffer[q];
                if (candidateId == attacker.Id)
                {
                    continue;
                }

                Entity target = world.GetEntityById(candidateId);
                if (!world.IsAlive(target) || !world.Has<Transform2D>(target))
                {
                    continue;
                }

                uint targetNetId = world.TryGet(target, out NetworkIdentity tNet) ? tNet.NetId : 0u;
                float targetRadius = world.TryGet(target, out Collider2DData tCol) && tCol.Radius > 0f
                    ? tCol.Radius
                    : 0.45f;

                ref Transform2D targetTransform = ref world.Get<Transform2D>(target);
                Vec2 toTarget = targetTransform.Position - origin;
                float dist = toTarget.Magnitude;
                if (dist > MeleeRange + targetRadius)
                {
                    continue;
                }

                Vec2 dirToTarget = dist > 1e-5f ? (toTarget / dist) : aimDir;
                if (dist >= 0.55f && Vec2.Dot(dirToTarget, aimDir) < MeleeArcMinDot)
                {
                    continue;
                }

                if (world.Has<MutantAI>(target) && world.Has<HealthData>(target))
                {
                    ApplyMeleeHitToMutant(world, attacker, attackerNetId, target, targetNetId, ref targetTransform, targetRadius, dirToTarget);
                    continue;
                }

                if (_pvpEnabled && world.Has<PlayerTag>(target) && world.Has<SurvivorVitals>(target))
                {
                    ApplyMeleeHitToPlayer(world, attacker, attackerNetId, target, targetNetId, ref targetTransform, targetRadius, dirToTarget);
                }
            }
        }

        private void ApplyMeleeHitToMutant(
            EcsWorld world,
            Entity attacker,
            uint attackerNetId,
            Entity target,
            uint targetNetId,
            ref Transform2D targetTransform,
            float targetRadius,
            Vec2 dirToTarget)
        {
            ref MutantAI mutant = ref world.Get<MutantAI>(target);
            if (mutant.IsDead)
            {
                return;
            }

            ref HealthData health = ref world.Get<HealthData>(target);
            health.Current -= MeleeDamage;
            health.HitFlashTimer = 0.12f;

            Vec2 knockedPos = targetTransform.Position + (dirToTarget * MeleeKnockbackDistance);
            targetTransform.Position = _collision != null
                ? _collision.ResolveCircleMovement(targetTransform.Position, knockedPos, targetRadius)
                : knockedPos;

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.HitConfirm,
                SourceNetId = attackerNetId,
                TargetNetId = targetNetId,
                Position = targetTransform.Position,
                Direction = dirToTarget,
                SubType = MeleeHitSubType,
                Value = (short)MathF.Round(MeleeDamage)
            });

            if (health.Current > 0f)
            {
                return;
            }

            health.Current = 0f;
            mutant.IsDead = true;
            mutant.RespawnTimer = ProjectileSystem.MutantRespawnSeconds;
            if (world.Has<Velocity2D>(target))
            {
                world.Get<Velocity2D>(target).Value = Vec2.Zero;
            }

            if (world.Has<SurvivorInventory>(attacker))
            {
                world.Get<SurvivorInventory>(attacker).Kills++;
            }

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.EntityDied,
                SourceNetId = attackerNetId,
                TargetNetId = targetNetId,
                Position = targetTransform.Position,
                Direction = dirToTarget,
                SubType = (byte)EntityKind.Mutant,
                Value = (short)mutant.Kind
            });
        }

        private void ApplyMeleeHitToPlayer(
            EcsWorld world,
            Entity attacker,
            uint attackerNetId,
            Entity target,
            uint targetNetId,
            ref Transform2D targetTransform,
            float targetRadius,
            Vec2 dirToTarget)
        {
            ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(target);
            if (!vitals.IsAlive)
            {
                return;
            }

            vitals.Health = MathF.Max(0f, vitals.Health - MeleeDamage);
            vitals.HitFlashTimer = 0.12f;

            Vec2 knockedPos = targetTransform.Position + (dirToTarget * MeleeKnockbackDistance);
            targetTransform.Position = _collision != null
                ? _collision.ResolveCircleMovement(targetTransform.Position, knockedPos, targetRadius)
                : knockedPos;

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.HitConfirm,
                SourceNetId = attackerNetId,
                TargetNetId = targetNetId,
                Position = targetTransform.Position,
                Direction = dirToTarget,
                SubType = MeleeHitSubType,
                Value = (short)MathF.Round(MeleeDamage)
            });

            if (vitals.Health > 0f)
            {
                return;
            }

            vitals.RunState = SurvivorRunState.Dead;
            vitals.RespawnTimer = ProjectileSystem.PlayerRespawnSeconds;
            if (world.Has<SurvivorInventory>(attacker))
            {
                world.Get<SurvivorInventory>(attacker).Kills++;
            }

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.EntityDied,
                SourceNetId = attackerNetId,
                TargetNetId = targetNetId,
                Position = targetTransform.Position,
                Direction = dirToTarget,
                SubType = (byte)EntityKind.Player,
                Value = 0
            });
        }

        private static bool TryReload(ref WeaponInventory weapons, WeaponDef def, EcsWorld world, uint playerNetId, Vec2 pos)
        {
            ushort currentAmmo = weapons.GetAmmo(def.Slot);
            ushort reserve = weapons.GetReserve(def.Slot);
            if (currentAmmo >= def.MagSize || reserve == 0)
            {
                return false;
            }

            int needed = def.MagSize - currentAmmo;
            ushort transfer = (ushort)(reserve < needed ? reserve : needed);
            weapons.SetAmmo(def.Slot, (ushort)(currentAmmo + transfer));
            weapons.SetReserve(def.Slot, (ushort)(reserve - transfer));
            weapons.FireCooldown = ReloadCooldownSeconds;

            world.FrameEvents.Add(new CombatEvent
            {
                Type = CombatEventType.WeaponReloaded,
                SourceNetId = playerNetId,
                TargetNetId = 0u,
                Position = pos,
                Direction = Vec2.Zero,
                SubType = def.Slot,
                Value = (short)(currentAmmo + transfer)
            });

            return true;
        }

        private static void SpawnProjectile(EcsWorld world, uint ownerNetId, Vec2 spawnPos, Vec2 dir, WeaponDef def)
        {
            Entity proj = world.CreateEntity();
            uint projNetId = world.AllocateNetworkId();
            world.RegisterNetworkEntity(projNetId, proj);

            world.Set(proj, new NetworkIdentity(projNetId, EntityKind.Projectile, def.Slot, true));
            world.Set(proj, new Transform2D(spawnPos, dir.ToAngle()));
            world.Set(proj, new Velocity2D(dir * def.ProjectileSpeed));
            world.Set(proj, new Collider2DData(ProjectileColliderRadius, false, true));
            world.Set(proj, new ProjectileData
            {
                OwnerNetId = ownerNetId,
                Damage = def.Damage,
                Speed = def.ProjectileSpeed,
                RemainingLife = def.ProjectileLifetime,
                WeaponSlot = def.Slot
            });
        }
    }
}
#endif
