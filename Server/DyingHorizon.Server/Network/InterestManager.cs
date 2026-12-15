using DyingHorizon.Server.Config;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;

namespace DyingHorizon.Server.Network;

// Spatial AOI manager with enter/exit hysteresis and per-entity dirty filtering.
// Owned by the simulation thread; scratch buffers are reused across ticks.
public sealed class InterestManager
{
    private readonly float _enterRadius;
    private readonly float _exitRadiusSq;
    private readonly float _combatEventRadiusSq;

    private readonly List<int> _aoiQueryBuffer = new(256);
    private readonly HashSet<uint> _inEnterRadius = new(256);
    private readonly List<EntitySpawnRecord> _enteredBuffer = new(64);
    private readonly List<EntityStateRecord> _updatedBuffer = new(128);
    private readonly List<uint> _exitedBuffer = new(64);
    private readonly List<CombatEvent> _eventsBuffer = new(64);
    private readonly PacketWriter _writer = new(4096);

    public InterestManager(ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _enterRadius = options.AoiRadius;
        float exitRadius = options.AoiExitRadius;
        _exitRadiusSq = exitRadius * exitRadius;
        _combatEventRadiusSq = options.CombatEventRadius * options.CombatEventRadius;
    }

    public void BuildAndEnqueueSnapshots(
        EcsWorld world,
        IReadOnlyList<ClientSession> sessions,
        int onlinePlayerCount)
    {
        ushort clampedOnline = (ushort)Math.Clamp(onlinePlayerCount, 0, ushort.MaxValue);
        List<CombatEvent> frameEvents = world.FrameEvents;

        for (int s = 0; s < sessions.Count; s++)
        {
            ClientSession session = sessions[s];
            if (!session.IsHandshaked || !session.Connection.IsOpen || !world.IsAlive(session.PlayerEntity))
            {
                continue;
            }

            if (!world.TryGet(session.PlayerEntity, out Transform2D playerTransform))
            {
                continue;
            }

            if (session.ConsumeNeedsFullResync())
            {
                session.VisibleEntities.Clear();
                session.LastSentStates.Clear();
            }

            Vec2 playerPos = playerTransform.Position;
            LocalPlayerVitalsDto vitalsDto = BuildLocalVitals(world, session.PlayerEntity);

            _inEnterRadius.Clear();
            _enteredBuffer.Clear();
            _updatedBuffer.Clear();
            _exitedBuffer.Clear();

            // Process the local player first so MaxSnapshotEntities cannot skip it in dense areas.
            ProcessInScopeEntity(world, session, session.PlayerEntity);

            world.SpatialGrid.QueryRadius(playerPos, _enterRadius, _aoiQueryBuffer);

            for (int i = 0; i < _aoiQueryBuffer.Count; i++)
            {
                Entity entity = world.GetEntityById(_aoiQueryBuffer[i]);
                if (!world.IsAlive(entity) || entity == session.PlayerEntity)
                {
                    continue;
                }

                ProcessInScopeEntity(world, session, entity);
            }

            // Check hysteresis band and exits for previously visible entities outside enterRadius.
            foreach (uint visibleNetId in session.VisibleEntities)
            {
                if (visibleNetId == session.PlayerNetId || _inEnterRadius.Contains(visibleNetId))
                {
                    continue;
                }

                if (!world.TryGetByNetworkId(visibleNetId, out Entity entity) ||
                    !world.TryGet(entity, out Transform2D tf) ||
                    Vec2.DistanceSquared(playerPos, tf.Position) > _exitRadiusSq)
                {
                    if (_exitedBuffer.Count < ProtocolConstants.MaxSnapshotEntities)
                    {
                        _exitedBuffer.Add(visibleNetId);
                    }
                    continue;
                }

                // Still inside the hysteresis band: send update only if dirty.
                if (world.TryGet(entity, out NetworkIdentity netIdentity))
                {
                    CachedEntitySnapshot current = ExtractSnapshot(world, entity, in netIdentity, in tf, out _, out _);
                    if (!session.LastSentStates.TryGetValue(visibleNetId, out CachedEntitySnapshot prev) ||
                        prev.IsDirtyComparedTo(in current))
                    {
                        if (_updatedBuffer.Count < ProtocolConstants.MaxSnapshotEntities)
                        {
                            _updatedBuffer.Add(ToStateRecord(visibleNetId, in current));
                            session.LastSentStates[visibleNetId] = current;
                        }
                    }
                }
            }

            for (int i = 0; i < _exitedBuffer.Count; i++)
            {
                uint exitedId = _exitedBuffer[i];
                session.VisibleEntities.Remove(exitedId);
                session.LastSentStates.Remove(exitedId);
            }

            _writer.Reset();
            ProtocolCodec.WriteWorldSnapshot(
                _writer,
                world.CurrentTick,
                session.LastProcessedInputSeq,
                clampedOnline,
                world.WorldTimeOfDay,
                in vitalsDto,
                _enteredBuffer,
                _updatedBuffer,
                _exitedBuffer);

            SendPacket(session.Connection, _writer.ToArray());

            if (frameEvents.Count > 0)
            {
                _eventsBuffer.Clear();
                for (int i = 0; i < frameEvents.Count && _eventsBuffer.Count < ProtocolConstants.MaxCombatEventsPerPacket; i++)
                {
                    CombatEvent ev = frameEvents[i];
                    if (ev.SourceNetId == session.PlayerNetId ||
                        ev.TargetNetId == session.PlayerNetId ||
                        Vec2.DistanceSquared(ev.Position, playerPos) <= _combatEventRadiusSq)
                    {
                        _eventsBuffer.Add(ev);
                    }
                }

                if (_eventsBuffer.Count > 0)
                {
                    _writer.Reset();
                    ProtocolCodec.WriteCombatEvents(_writer, world.CurrentTick, _eventsBuffer);
                    SendPacket(session.Connection, _writer.ToArray());
                }
            }
        }
    }

    private void ProcessInScopeEntity(EcsWorld world, ClientSession session, Entity entity)
    {
        if (!world.TryGet(entity, out NetworkIdentity netId) ||
            !world.TryGet(entity, out Transform2D tf))
        {
            return;
        }

        if (!_inEnterRadius.Add(netId.NetId))
        {
            return;
        }

        CachedEntitySnapshot current = ExtractSnapshot(world, entity, in netId, in tf, out float maxHp, out string label);
        bool isLocalPlayer = netId.NetId == session.PlayerNetId;

        if (!session.VisibleEntities.Contains(netId.NetId))
        {
            if (_enteredBuffer.Count >= ProtocolConstants.MaxSnapshotEntities)
            {
                return;
            }

            _enteredBuffer.Add(new EntitySpawnRecord
            {
                NetId = netId.NetId,
                Kind = (byte)netId.Kind,
                SubType = netId.SubType,
                X = current.X,
                Y = current.Y,
                Vx = current.Vx,
                Vy = current.Vy,
                AimRad = current.AimRad,
                Hp = current.Hp,
                MaxHp = maxHp,
                Flags = current.Flags,
                WeaponSlot = current.WeaponSlot,
                Label = label
            });

            session.VisibleEntities.Add(netId.NetId);
            session.LastSentStates[netId.NetId] = current;
            return;
        }

        if (_updatedBuffer.Count >= ProtocolConstants.MaxSnapshotEntities)
        {
            return;
        }

        bool dirty = isLocalPlayer ||
                     !session.LastSentStates.TryGetValue(netId.NetId, out CachedEntitySnapshot prev) ||
                     prev.IsDirtyComparedTo(in current);

        if (dirty)
        {
            _updatedBuffer.Add(ToStateRecord(netId.NetId, in current));
            session.LastSentStates[netId.NetId] = current;
        }
    }

    private static CachedEntitySnapshot ExtractSnapshot(
        EcsWorld world,
        Entity entity,
        in NetworkIdentity netId,
        in Transform2D tf,
        out float maxHp,
        out string label)
    {
        Vec2 vel = world.TryGet(entity, out Velocity2D velocity) ? velocity.Value : Vec2.Zero;
        float aimRad = tf.RotationRad;
        float hp = 0f;
        maxHp = 0f;
        byte flags = EntitySnapshotFlags.None;
        sbyte weaponSlot = PlayerInputState.WeaponSlotUnarmed;
        label = string.Empty;

        switch (netId.Kind)
        {
            case EntityKind.Player:
                if (world.TryGet(entity, out SurvivorVitals vitals))
                {
                    hp = vitals.Health;
                    maxHp = vitals.MaxHealth;
                    if (!vitals.IsAlive) flags |= EntitySnapshotFlags.IsDead;
                    if (vitals.HitFlashTimer > 0f) flags |= EntitySnapshotFlags.HitFlash;
                    if (vitals.IsStealth) flags |= EntitySnapshotFlags.IsStealth;
                }

                if (world.TryGet(entity, out FacingState playerFacing))
                {
                    if (playerFacing.FlipX) flags |= EntitySnapshotFlags.FlipX;
                    if (playerFacing.IsMoving) flags |= EntitySnapshotFlags.IsMoving;
                    if (playerFacing.AimDirection.SqrMagnitude > 1e-4f)
                    {
                        aimRad = playerFacing.AimDirection.ToAngle();
                    }
                }

                if (world.TryGet(entity, out WeaponInventory wpn))
                {
                    weaponSlot = wpn.ActiveSlot;
                }

                if (world.EntityLabels.TryGetValue(netId.NetId, out string? playerLabel) && playerLabel != null)
                {
                    label = playerLabel;
                }
                break;

            case EntityKind.Mutant:
                if (world.TryGet(entity, out HealthData health))
                {
                    hp = health.Current;
                    maxHp = health.Max;
                    if (health.HitFlashTimer > 0f) flags |= EntitySnapshotFlags.HitFlash;
                }

                if (world.TryGet(entity, out MutantAI ai) && ai.IsDead)
                {
                    flags |= EntitySnapshotFlags.IsDead;
                }

                if (world.TryGet(entity, out FacingState mutantFacing))
                {
                    if (mutantFacing.FlipX) flags |= EntitySnapshotFlags.FlipX;
                    if (mutantFacing.IsMoving) flags |= EntitySnapshotFlags.IsMoving;
                    if (mutantFacing.AimDirection.SqrMagnitude > 1e-4f)
                    {
                        aimRad = mutantFacing.AimDirection.ToAngle();
                    }
                }
                break;

            case EntityKind.Projectile:
                if (world.TryGet(entity, out ProjectileData proj))
                {
                    weaponSlot = (sbyte)proj.WeaponSlot;
                }
                break;

            case EntityKind.Loot:
                aimRad = 0f;
                if (world.TryGet(entity, out LootItem loot))
                {
                    if (loot.IsAvailable)
                    {
                        flags |= EntitySnapshotFlags.IsAvailable;
                    }

                    if (loot.Kind == LootKind.WeaponPickup)
                    {
                        weaponSlot = (sbyte)loot.SubType;
                    }
                }
                break;
        }

        return new CachedEntitySnapshot
        {
            X = tf.Position.X,
            Y = tf.Position.Y,
            Vx = vel.X,
            Vy = vel.Y,
            AimRad = aimRad,
            Hp = hp,
            Flags = flags,
            WeaponSlot = weaponSlot
        };
    }

    private static EntityStateRecord ToStateRecord(uint netId, in CachedEntitySnapshot s)
    {
        return new EntityStateRecord
        {
            NetId = netId,
            X = s.X,
            Y = s.Y,
            Vx = s.Vx,
            Vy = s.Vy,
            AimRad = s.AimRad,
            Hp = s.Hp,
            Flags = s.Flags,
            WeaponSlot = s.WeaponSlot
        };
    }

    private static LocalPlayerVitalsDto BuildLocalVitals(EcsWorld world, Entity player)
    {
        SurvivorVitals v = world.TryGet(player, out SurvivorVitals vitals) ? vitals : SurvivorVitals.CreateDefault();
        SurvivorInventory inv = world.TryGet(player, out SurvivorInventory inventory) ? inventory : SurvivorInventory.CreateDefault();
        WeaponInventory wpn = world.TryGet(player, out WeaponInventory weapons) ? weapons : WeaponInventory.CreateDefault();

        return new LocalPlayerVitalsDto
        {
            Health = v.Health,
            MaxHealth = v.MaxHealth,
            Hunger = v.Hunger,
            Thirst = v.Thirst,
            Radiation = v.Radiation,
            Stamina = v.Stamina,
            StatusFlags = v.StatusFlags,
            Bandages = inv.Bandages,
            Medkits = inv.Medkits,
            Rations = inv.Rations,
            WaterBottles = inv.WaterBottles,
            AntiRads = inv.AntiRads,
            Resources = inv.ResourcesCollected,
            TargetResources = inv.TargetResources,
            RunState = v.RunState,
            ActiveWeaponSlot = wpn.ActiveSlot,
            CurrentAmmo = wpn.GetAmmo(wpn.ActiveSlot),
            ReserveAmmo = wpn.GetReserve(wpn.ActiveSlot),
            FireCooldown = wpn.FireCooldown,
            UnlockedWeaponsMask = inv.UnlockedWeaponsMask
        };
    }

    private static void SendPacket(IConnection connection, byte[] payload)
    {
        if (connection is WebSocketConnection wsConn)
        {
            wsConn.EnqueueSendBuffer(payload);
        }
        else
        {
            _ = connection.SendAsync(payload);
        }
    }
}
