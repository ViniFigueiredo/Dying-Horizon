#if !DH_WEBGL_THIN_CLIENT
using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Systems
{
    public sealed class LootAndPickupSystem : IEcsSystem
    {
        public const float PickupRadius = 0.85f;
        public const float MedkitHealAmount = SurvivalVitalsSystem.MedkitHealAmount;
        public const float RationRestoreAmount = SurvivalVitalsSystem.RationHungerRestore;
        public const float AntiRadReduceAmount = SurvivalVitalsSystem.AntiRadReduceAmount;

        private readonly List<int> _queryBuffer = new List<int>(32);

        public void Update(EcsWorld world, float dt)
        {
            ComponentStore<LootItem> lootStore = world.GetStore<LootItem>();
            ReadOnlySpan<int> lootIds = lootStore.DenseEntityIds;

            for (int i = 0; i < lootIds.Length; i++)
            {
                Entity lootEntity = world.GetEntityById(lootIds[i]);
                if (!world.IsAlive(lootEntity) || !world.Has<Transform2D>(lootEntity))
                {
                    continue;
                }

                ref LootItem loot = ref world.Get<LootItem>(lootEntity);
                if (!loot.IsAvailable)
                {
                    loot.RespawnTimer -= dt;
                    if (loot.RespawnTimer <= 0f)
                    {
                        loot.IsAvailable = true;
                        loot.RespawnTimer = 0f;
                    }

                    continue;
                }

                Vec2 lootPos = world.Get<Transform2D>(lootEntity).Position;
                Entity collector = FindNearestAlivePlayer(world, lootPos, PickupRadius);
                if (!collector.IsValid)
                {
                    continue;
                }

                if (!TryApplyPickup(world, collector, in loot))
                {
                    continue;
                }

                loot.IsAvailable = false;
                loot.RespawnTimer = loot.RespawnDuration > 0f
                    ? loot.RespawnDuration
                    : (loot.Kind == LootKind.WeaponPickup ? 6.0f : 30.0f);

                uint playerNetId = world.TryGet(collector, out NetworkIdentity pNet) ? pNet.NetId : 0u;
                uint lootNetId = world.TryGet(lootEntity, out NetworkIdentity lNet) ? lNet.NetId : 0u;

                world.FrameEvents.Add(new CombatEvent
                {
                    Type = CombatEventType.PickupCollected,
                    SourceNetId = playerNetId,
                    TargetNetId = lootNetId,
                    Position = lootPos,
                    Direction = Vec2.Zero,
                    SubType = (byte)loot.Kind,
                    Value = (short)loot.Amount
                });
            }
        }

        private Entity FindNearestAlivePlayer(EcsWorld world, Vec2 center, float radius)
        {
            world.SpatialGrid.QueryRadius(center, radius, _queryBuffer);

            Entity best = Entity.None;
            float bestDistSq = radius * radius;

            for (int i = 0; i < _queryBuffer.Count; i++)
            {
                Entity candidate = world.GetEntityById(_queryBuffer[i]);
                if (!world.IsAlive(candidate) ||
                    !world.Has<PlayerTag>(candidate) ||
                    !world.Has<Transform2D>(candidate))
                {
                    continue;
                }

                if (world.TryGet(candidate, out SurvivorVitals vitals) && !vitals.IsAlive)
                {
                    continue;
                }

                Vec2 pos = world.Get<Transform2D>(candidate).Position;
                float distSq = Vec2.DistanceSquared(center, pos);
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    best = candidate;
                }
            }

            return best;
        }

        private static bool TryApplyPickup(EcsWorld world, Entity player, in LootItem loot)
        {
            int addAmount = loot.Amount > 0 ? loot.Amount : 1;

            switch (loot.Kind)
            {
                case LootKind.ResourceCrate:
                    if (world.Has<SurvivorInventory>(player))
                    {
                        world.Get<SurvivorInventory>(player).ResourcesCollected += addAmount;
                        return true;
                    }
                    return false;

                case LootKind.WeaponPickup:
                    if (loot.SubType < WeaponCatalog.Count)
                    {
                        if (world.Has<SurvivorInventory>(player))
                        {
                            world.Get<SurvivorInventory>(player).UnlockWeapon(loot.SubType);
                        }

                        if (world.Has<WeaponInventory>(player))
                        {
                            ref WeaponInventory wpn = ref world.Get<WeaponInventory>(player);
                            wpn.ActiveSlot = (sbyte)loot.SubType;
                            wpn.RefillWeapon(loot.SubType);
                        }
                        return true;
                    }
                    return false;

                case LootKind.Bandage:
                    return TryCollectOrAutoUse(
                        world,
                        player,
                        QuickUseSlot.Bandage,
                        addAmount,
                        (ref SurvivorInventory inv) => ref inv.Bandages,
                        (in SurvivorVitals v) => v.IsBleeding || v.Health < v.MaxHealth);

                case LootKind.Medkit:
                    return TryCollectOrAutoUse(
                        world,
                        player,
                        QuickUseSlot.Medkit,
                        addAmount,
                        (ref SurvivorInventory inv) => ref inv.Medkits,
                        (in SurvivorVitals v) => v.IsBleeding || v.Health < v.MaxHealth);

                case LootKind.Ration:
                    return TryCollectOrAutoUse(
                        world,
                        player,
                        QuickUseSlot.Ration,
                        addAmount,
                        (ref SurvivorInventory inv) => ref inv.Rations,
                        (in SurvivorVitals v) => v.Hunger < 95f || v.Health < v.MaxHealth);

                case LootKind.WaterBottle:
                    return TryCollectOrAutoUse(
                        world,
                        player,
                        QuickUseSlot.Water,
                        addAmount,
                        (ref SurvivorInventory inv) => ref inv.WaterBottles,
                        (in SurvivorVitals v) => v.Thirst < 95f || v.Stamina < 95f);

                case LootKind.AntiRad:
                    return TryCollectOrAutoUse(
                        world,
                        player,
                        QuickUseSlot.AntiRad,
                        addAmount,
                        (ref SurvivorInventory inv) => ref inv.AntiRads,
                        (in SurvivorVitals v) => v.Radiation > 5f);

                default:
                    return false;
            }
        }

        private delegate ref byte InventorySlotSelector(ref SurvivorInventory inv);
        private delegate bool NeedsAutoUsePredicate(in SurvivorVitals vitals);

        private static bool TryCollectOrAutoUse(
            EcsWorld world,
            Entity player,
            byte quickUseSlot,
            int amount,
            InventorySlotSelector slotSelector,
            NeedsAutoUsePredicate needsAutoUse)
        {
            if (world.Has<SurvivorInventory>(player))
            {
                ref SurvivorInventory inv = ref world.Get<SurvivorInventory>(player);
                ref byte count = ref slotSelector(ref inv);
                if (count < SurvivorInventory.MaxCarryPerItem)
                {
                    int next = count + amount;
                    count = next > SurvivorInventory.MaxCarryPerItem ? SurvivorInventory.MaxCarryPerItem : (byte)next;
                    return true;
                }
            }

            // Backpack slot full (or no inventory): auto-consume immediately if the stat is low.
            if (world.Has<SurvivorVitals>(player))
            {
                ref SurvivorVitals vitals = ref world.Get<SurvivorVitals>(player);
                if (needsAutoUse(in vitals))
                {
                    return SurvivalVitalsSystem.ApplyConsumableEffect(quickUseSlot, ref vitals);
                }
            }

            return false;
        }
    }
}
#endif
