using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using DyingHorizon.Shared.Systems;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Client
{
    public struct InterpolatedEntityView
    {
        public uint NetId;
        public EntityKind Kind;
        public byte SubType;
        public Vec2 Position;
        public Vec2 Velocity;
        public float AimRad;
        public float Hp;
        public float MaxHp;
        public byte Flags;
        public sbyte WeaponSlot;
        public string Label;
        public bool IsLocalPlayer;
    }

    public sealed class ClientEcsSession
    {
        private const int MaxSamplesPerEntity = 8;

        private struct SnapshotSample
        {
            public float ReceiveTime;
            public uint ServerTick;
            public Vec2 Position;
            public Vec2 Velocity;
            public float AimRad;
            public float Hp;
            public byte Flags;
            public sbyte WeaponSlot;
        }

        private sealed class RemoteEntityBuffer
        {
            public uint NetId;
            public EntityKind Kind;
            public byte SubType;
            public float MaxHp;
            public string Label;
            public readonly SnapshotSample[] Samples = new SnapshotSample[MaxSamplesPerEntity];
            public int SampleCount;

            public void Push(in SnapshotSample sample)
            {
                if (SampleCount < MaxSamplesPerEntity)
                {
                    Samples[SampleCount++] = sample;
                }
                else
                {
                    for (int i = 1; i < MaxSamplesPerEntity; i++)
                    {
                        Samples[i - 1] = Samples[i];
                    }

                    Samples[MaxSamplesPerEntity - 1] = sample;
                }
            }

            public SnapshotSample Latest => Samples[SampleCount - 1];
        }

        private readonly PacketWriter _writer = new PacketWriter(256);
        private readonly Dictionary<uint, RemoteEntityBuffer> _remoteBuffers = new Dictionary<uint, RemoteEntityBuffer>(256);
        private readonly List<uint> _activeNetIds = new List<uint>(256);
        private readonly HashSet<uint> _activeNetIdSet = new HashSet<uint>();

        private Vec2 _prevLocalPredictedPos;
        private Vec2 _currLocalPredictedPos;
        private float _lastPredictionTime;
        private float _lastPredictionStepDt = 0.05f;
        private bool _hasLocalPredictionSample;
        private bool _hasRttSample;

        public EcsWorld World { get; private set; }
        public WorldConfig WorldConfig { get; private set; }
        public WorldGenerator WorldGenerator { get; private set; }
        public WorldCollision WorldCollision { get; private set; }
        public ClientPredictionController Prediction { get; } = new ClientPredictionController();

        public bool HasWelcome { get; private set; }
        public uint LocalPlayerNetId { get; private set; }
        public Entity LocalPlayerEntity { get; private set; }
        public uint LastServerTick { get; private set; }
        public ushort OnlinePlayerCount { get; private set; }
        public byte ServerTickRateHz { get; private set; } = 20;
        public float ServerTickInterval => ServerTickRateHz > 0 ? 1f / ServerTickRateHz : 0.05f;
        public float WorldTimeOfDay { get; private set; } = EcsWorld.InitialWorldTimeOfDay;
        public int LocalKills { get; private set; }
        public LocalPlayerVitalsDto LocalVitals { get; private set; }
        public float RttMs { get; private set; }
        public string LastServerNotice { get; private set; }
        public byte LastServerNoticeSeverity { get; private set; }
        public float LastServerNoticeTime { get; private set; }
        public IReadOnlyList<uint> ActiveNetIds => _activeNetIds;

        public event Action<S2C_Welcome> OnWelcomeReceived;
        public event Action<uint, EntityKind, byte> OnEntityEntered;
        public event Action<uint> OnEntityExited;
        public event Action<CombatEvent> OnCombatEvent;
        public event Action<byte, string> OnServerNotice;

        public void Reset()
        {
            HasWelcome = false;
            LocalPlayerNetId = 0u;
            LocalPlayerEntity = Entity.None;
            LastServerTick = 0u;
            OnlinePlayerCount = 0;
            WorldTimeOfDay = EcsWorld.InitialWorldTimeOfDay;
            LocalKills = 0;
            LocalVitals = default;
            RttMs = 0f;
            _hasRttSample = false;
            _hasLocalPredictionSample = false;
            World = null;
            WorldGenerator = null;
            WorldCollision = null;
            Prediction.Reset();
            _remoteBuffers.Clear();
            _activeNetIds.Clear();
            _activeNetIdSet.Clear();
        }

        public void SendHello(INetworkClientTransport transport, string playerName)
        {
            if (transport == null || !transport.IsOpen)
            {
                return;
            }

            _writer.Reset();
            var hello = new C2S_Hello
            {
                ProtocolVersion = ProtocolConstants.ProtocolVersion,
                PlayerName = string.IsNullOrWhiteSpace(playerName) ? ClientConfig.DefaultPlayerName : playerName.Trim()
            };
            ProtocolCodec.WriteHello(_writer, in hello);
            SendPacketBytes(transport, _writer.ToArray());
        }

        public void SubmitLocalInput(INetworkClientTransport transport, C2S_Input input, float dt, float currentTime)
        {
            if (!HasWelcome || World == null || !World.IsAlive(LocalPlayerEntity))
            {
                return;
            }

            if (World.Has<Transform2D>(LocalPlayerEntity))
            {
                _prevLocalPredictedPos = World.Get<Transform2D>(LocalPlayerEntity).Position;
            }

            Prediction.RecordAndPredict(World, LocalPlayerEntity, WorldCollision, ref input, dt);

            if (World.Has<Transform2D>(LocalPlayerEntity))
            {
                _currLocalPredictedPos = World.Get<Transform2D>(LocalPlayerEntity).Position;
                _lastPredictionTime = currentTime;
                _lastPredictionStepDt = dt > 1e-4f ? dt : 0.05f;
                _hasLocalPredictionSample = true;
            }

            if (transport != null && transport.IsOpen)
            {
                _writer.Reset();
                ProtocolCodec.WriteInput(_writer, in input);
                SendPacketBytes(transport, _writer.ToArray());
            }
        }

        public void SendPing(INetworkClientTransport transport)
        {
            if (transport == null || !transport.IsOpen)
            {
                return;
            }

            _writer.Reset();
            var ping = new C2S_Ping
            {
                ClientTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            ProtocolCodec.WritePing(_writer, in ping);
            SendPacketBytes(transport, _writer.ToArray());
        }

        public void SendDisconnect(INetworkClientTransport transport, DisconnectReason reason)
        {
            if (transport == null || !transport.IsOpen)
            {
                return;
            }

            _writer.Reset();
            var msg = new C2S_Disconnect { Reason = (byte)reason };
            ProtocolCodec.WriteDisconnect(_writer, in msg);
            SendPacketBytes(transport, _writer.ToArray());
        }

        public void ProcessIncomingPackets(INetworkClientTransport transport, float currentTime)
        {
            if (transport == null)
            {
                return;
            }

            int processed = 0;
            while (processed < 128 && transport.TryDequeueReceived(out byte[] payload))
            {
                processed++;
                if (payload == null || payload.Length == 0)
                {
                    continue;
                }

                if (!ProtocolCodec.TryPeekPacketType(payload, out PacketType packetType))
                {
                    continue;
                }

                PacketReader reader = new PacketReader(payload);
                switch (packetType)
                {
                    case PacketType.S2C_Welcome:
                        if (ProtocolCodec.TryReadWelcome(ref reader, out S2C_Welcome welcome))
                        {
                            HandleWelcome(in welcome, currentTime);
                        }
                        break;

                    case PacketType.S2C_WorldSnapshot:
                        if (ProtocolCodec.TryReadWorldSnapshot(ref reader, out S2C_WorldSnapshot snapshot))
                        {
                            HandleWorldSnapshot(in snapshot, currentTime);
                        }
                        break;

                    case PacketType.S2C_CombatEvents:
                        if (ProtocolCodec.TryReadCombatEvents(ref reader, out S2C_CombatEvents combatEvents))
                        {
                            HandleCombatEvents(in combatEvents);
                        }
                        break;

                    case PacketType.S2C_Pong:
                        if (ProtocolCodec.TryReadPong(ref reader, out S2C_Pong pong))
                        {
                            HandlePong(in pong);
                        }
                        break;

                    case PacketType.S2C_ServerNotice:
                        if (ProtocolCodec.TryReadServerNotice(ref reader, out S2C_ServerNotice notice))
                        {
                            HandleServerNotice(in notice, currentTime);
                        }
                        break;
                }
            }
        }

        public void UpdateFrame(float dt)
        {
            Prediction.DecayVisualCorrection(dt);
        }

        public bool TryGetLocalPlayerWorldPosition(out Vec2 position)
        {
            if (HasWelcome && World != null && World.IsAlive(LocalPlayerEntity) && World.Has<Transform2D>(LocalPlayerEntity))
            {
                position = World.Get<Transform2D>(LocalPlayerEntity).Position + Prediction.VisualCorrectionOffset;
                return true;
            }

            position = Vec2.Zero;
            return false;
        }

        public bool TryGetLocalPlayerChunk(out int chunkX, out int chunkY)
        {
            if (HasWelcome && TryGetLocalPlayerWorldPosition(out Vec2 pos))
            {
                WorldConfig.WorldToTile(pos, out int tx, out int ty);
                if (WorldConfig.TileToChunk(tx, ty, out chunkX, out chunkY, out _, out _))
                {
                    return true;
                }
            }

            chunkX = -1;
            chunkY = -1;
            return false;
        }

        public BiomeType GetLocalPlayerBiome()
        {
            if (WorldGenerator != null && TryGetLocalPlayerWorldPosition(out Vec2 pos))
            {
                return WorldGenerator.GetBiomeAt(pos.X, pos.Y);
            }

            return BiomeType.CoastalBeach;
        }

        public string GetLocalZoneDisplayName()
        {
            if (WorldGenerator == null || !TryGetLocalPlayerWorldPosition(out Vec2 pos))
            {
                return "Coastal Shoreline";
            }

            int tx = (int)MathF.Floor(pos.X);
            int ty = (int)MathF.Floor(pos.Y);
            TileData tile = WorldGenerator.SampleTile(tx, ty);
            if (tile.Tile == TileType.AsphaltRoad)
            {
                return "Highway";
            }

            if (WorldCollision != null && WorldConfig.TileToChunk(tx, ty, out int cx, out int cy, out _, out _))
            {
                WorldChunk chunk = WorldCollision.GetOrLoadChunk(cx, cy);
                if (chunk != null && chunk.StaticProps != null)
                {
                    bool hasMilitary = false;
                    bool hasVillageHouse = false;
                    for (int i = 0; i < chunk.StaticProps.Length; i++)
                    {
                        PropKind k = chunk.StaticProps[i].Kind;
                        if (k == PropKind.MilitaryTent || k == PropKind.SandbagBarricade)
                        {
                            hasMilitary = true;
                            break;
                        }
                        if (k == PropKind.AbandonedHouse || k == PropKind.AbandonedShack)
                        {
                            hasVillageHouse = true;
                        }
                    }

                    if (hasMilitary) return "Military Checkpoint";
                    if (hasVillageHouse && (tile.Biome == BiomeType.CoastalGrass || tile.Biome == BiomeType.CoastalBeach))
                    {
                        return "Coastal Village";
                    }
                }
            }

            switch (tile.Biome)
            {
                case BiomeType.DeepOcean: return "Deep Ocean";
                case BiomeType.ShallowCoast: return "Shallow Coast";
                case BiomeType.CoastalBeach: return "Coastal Shoreline";
                case BiomeType.CoastalGrass: return "Coastal Forest";
                case BiomeType.UrbanRuins: return "Urban Ruins";
                case BiomeType.IndustrialWasteland: return "Industrial Yard";
                case BiomeType.RadiationZone: return "Radiation Zone";
                default: return tile.Biome.ToString();
            }
        }

        public void CopyRemotePlayerPositions(List<Vec2> output)
        {
            output.Clear();
            if (!HasWelcome)
            {
                return;
            }

            foreach (KeyValuePair<uint, RemoteEntityBuffer> kvp in _remoteBuffers)
            {
                RemoteEntityBuffer buf = kvp.Value;
                if (buf.Kind == EntityKind.Player && buf.SampleCount > 0)
                {
                    SnapshotSample latest = buf.Latest;
                    if ((latest.Flags & EntitySnapshotFlags.IsDead) == 0)
                    {
                        output.Add(latest.Position);
                    }
                }
            }
        }

        public bool TryGetInterpolatedEntity(uint netId, float renderTime, float interpDelay, out InterpolatedEntityView view)
        {
            view = default;
            if (!HasWelcome || World == null)
            {
                return false;
            }

            if (netId == LocalPlayerNetId)
            {
                if (!World.IsAlive(LocalPlayerEntity) || !World.Has<Transform2D>(LocalPlayerEntity))
                {
                    return false;
                }

                Transform2D tr = World.Get<Transform2D>(LocalPlayerEntity);
                Velocity2D vel = World.TryGet(LocalPlayerEntity, out Velocity2D v) ? v : default;
                FacingState face = World.TryGet(LocalPlayerEntity, out FacingState f) ? f : new FacingState(Vec2.Right);

                Vec2 pos = tr.Position;
                if (_hasLocalPredictionSample)
                {
                    float alpha = (renderTime - _lastPredictionTime) / _lastPredictionStepDt;
                    if (alpha < 0f) alpha = 0f;
                    if (alpha > 1f) alpha = 1f;
                    pos = Vec2.Lerp(_prevLocalPredictedPos, _currLocalPredictedPos, alpha);
                }

                pos = pos + Prediction.VisualCorrectionOffset;

                byte flags = EntitySnapshotFlags.None;
                if (face.FlipX) flags |= EntitySnapshotFlags.FlipX;
                if (face.IsMoving) flags |= EntitySnapshotFlags.IsMoving;
                if (LocalVitals.RunState == SurvivorRunState.Dead) flags |= EntitySnapshotFlags.IsDead;

                World.EntityLabels.TryGetValue(netId, out string localLabel);

                view = new InterpolatedEntityView
                {
                    NetId = netId,
                    Kind = EntityKind.Player,
                    SubType = 0,
                    Position = pos,
                    Velocity = vel.Value,
                    AimRad = tr.RotationRad,
                    Hp = LocalVitals.Health,
                    MaxHp = LocalVitals.MaxHealth > 0f ? LocalVitals.MaxHealth : 100f,
                    Flags = flags,
                    WeaponSlot = LocalVitals.ActiveWeaponSlot,
                    Label = localLabel ?? string.Empty,
                    IsLocalPlayer = true
                };
                return true;
            }

            if (!_remoteBuffers.TryGetValue(netId, out RemoteEntityBuffer buf) || buf.SampleCount == 0)
            {
                return false;
            }

            float targetTime = renderTime - interpDelay;
            SnapshotSample chosen;
            Vec2 interpPos;
            float interpAim;

            if (buf.SampleCount == 1 || targetTime <= buf.Samples[0].ReceiveTime)
            {
                chosen = buf.Samples[0];
                interpPos = chosen.Position;
                interpAim = chosen.AimRad;
            }
            else if (targetTime >= buf.Samples[buf.SampleCount - 1].ReceiveTime)
            {
                chosen = buf.Samples[buf.SampleCount - 1];
                float extra = targetTime - chosen.ReceiveTime;
                if (extra > 0.05f) extra = 0.05f;
                interpPos = chosen.Position + (chosen.Velocity * extra);
                interpAim = chosen.AimRad;
            }
            else
            {
                int idx = buf.SampleCount - 2;
                for (int i = 0; i < buf.SampleCount - 1; i++)
                {
                    if (buf.Samples[i].ReceiveTime <= targetTime && buf.Samples[i + 1].ReceiveTime >= targetTime)
                    {
                        idx = i;
                        break;
                    }
                }

                SnapshotSample a = buf.Samples[idx];
                SnapshotSample b = buf.Samples[idx + 1];
                float span = b.ReceiveTime - a.ReceiveTime;
                float t = span > 1e-4f ? (targetTime - a.ReceiveTime) / span : 1f;
                if (t < 0f) t = 0f;
                if (t > 1f) t = 1f;

                // Snap instead of interpolating across large teleports (e.g. respawn).
                if (Vec2.DistanceSquared(a.Position, b.Position) > 16f)
                {
                    interpPos = b.Position;
                    interpAim = b.AimRad;
                }
                else
                {
                    interpPos = Vec2.Lerp(a.Position, b.Position, t);
                    interpAim = LerpAngleRadians(a.AimRad, b.AimRad, t);
                }

                chosen = b;
            }

            view = new InterpolatedEntityView
            {
                NetId = buf.NetId,
                Kind = buf.Kind,
                SubType = buf.SubType,
                Position = interpPos,
                Velocity = chosen.Velocity,
                AimRad = interpAim,
                Hp = chosen.Hp,
                MaxHp = buf.MaxHp,
                Flags = chosen.Flags,
                WeaponSlot = chosen.WeaponSlot,
                Label = buf.Label ?? string.Empty,
                IsLocalPlayer = false
            };
            return true;
        }

        private void HandleWelcome(in S2C_Welcome welcome, float currentTime)
        {
            Reset();

            ServerTickRateHz = welcome.TickRateHz > 0 ? welcome.TickRateHz : (byte)20;
            WorldConfig = new WorldConfig(welcome.WorldSeed, welcome.ChunksX, welcome.ChunksY, welcome.ChunkSize);
            WorldGenerator = new WorldGenerator(WorldConfig);
            WorldCollision = new WorldCollision(WorldGenerator);
            World = new EcsWorld(isServer: false, fixedDeltaTime: ServerTickInterval, rngSeed: welcome.WorldSeed);
            World.CurrentTick = welcome.ServerTick;

            LocalPlayerNetId = welcome.PlayerNetId;
            LastServerTick = welcome.ServerTick;
            HasWelcome = true;

            Vec2 spawnPos = new Vec2(welcome.SpawnX, welcome.SpawnY);
            LocalPlayerEntity = CreateLocalPlayerEntity(welcome.PlayerNetId, spawnPos);
            _prevLocalPredictedPos = spawnPos;
            _currLocalPredictedPos = spawnPos;
            _lastPredictionTime = currentTime;
            _hasLocalPredictionSample = true;

            LocalVitals = new LocalPlayerVitalsDto
            {
                Health = 100f,
                MaxHealth = 100f,
                Hunger = 100f,
                Thirst = 100f,
                Radiation = 0f,
                Stamina = 100f,
                StatusFlags = SurvivorStatusFlags.None,
                Bandages = 1,
                Medkits = 0,
                Rations = 1,
                WaterBottles = 1,
                AntiRads = 0,
                Resources = 0,
                TargetResources = 5,
                RunState = SurvivorRunState.Alive,
                ActiveWeaponSlot = 0,
                CurrentAmmo = WeaponCatalog.Get(0).MagSize,
                ReserveAmmo = WeaponCatalog.Get(0).InitialReserve,
                FireCooldown = 0f,
                UnlockedWeaponsMask = 1
            };

            OnWelcomeReceived?.Invoke(welcome);
        }

        private void HandleWorldSnapshot(in S2C_WorldSnapshot snapshot, float currentTime)
        {
            if (!HasWelcome || World == null)
            {
                return;
            }

            if (snapshot.ServerTick < LastServerTick && LastServerTick - snapshot.ServerTick < 10000u)
            {
                // Ignore out-of-order stale snapshot.
                return;
            }

            LastServerTick = snapshot.ServerTick;
            OnlinePlayerCount = snapshot.OnlinePlayerCount;
            WorldTimeOfDay = snapshot.WorldTimeOfDay;
            LocalVitals = snapshot.LocalVitals;
            World.CurrentTick = snapshot.ServerTick;
            World.SimulationTime = snapshot.ServerTick * ServerTickInterval;
            World.WorldTimeOfDay = snapshot.WorldTimeOfDay;

            SyncLocalVitalsIntoEcs(in snapshot.LocalVitals);

            if (snapshot.Entered != null)
            {
                for (int i = 0; i < snapshot.Entered.Length; i++)
                {
                    ApplyEnteredRecord(in snapshot.Entered[i], snapshot.ServerTick, snapshot.LastProcessedInputSeq, currentTime);
                }
            }

            if (snapshot.Updated != null)
            {
                for (int i = 0; i < snapshot.Updated.Length; i++)
                {
                    ApplyUpdatedRecord(in snapshot.Updated[i], snapshot.ServerTick, snapshot.LastProcessedInputSeq, currentTime);
                }
            }

            if (snapshot.ExitedNetIds != null)
            {
                for (int i = 0; i < snapshot.ExitedNetIds.Length; i++)
                {
                    ApplyExitedNetId(snapshot.ExitedNetIds[i]);
                }
            }

            World.FlushDestroyed();
        }

        private void ApplyEnteredRecord(in EntitySpawnRecord rec, uint serverTick, uint lastProcessedInputSeq, float currentTime)
        {
            EntityKind kind = (EntityKind)rec.Kind;
            Vec2 pos = new Vec2(rec.X, rec.Y);
            Vec2 vel = new Vec2(rec.Vx, rec.Vy);

            if (rec.NetId == LocalPlayerNetId)
            {
                if (!string.IsNullOrEmpty(rec.Label))
                {
                    World.EntityLabels[rec.NetId] = rec.Label;
                }

                bool isAlive = (rec.Flags & EntitySnapshotFlags.IsDead) == 0 && LocalVitals.RunState == SurvivorRunState.Alive;
                Prediction.Reconcile(World, LocalPlayerEntity, WorldCollision, lastProcessedInputSeq, pos, vel, rec.AimRad, isAlive);
                if (World.Has<Transform2D>(LocalPlayerEntity))
                {
                    _currLocalPredictedPos = World.Get<Transform2D>(LocalPlayerEntity).Position;
                    _prevLocalPredictedPos = _currLocalPredictedPos;
                }

                TrackActiveNetId(rec.NetId);
                OnEntityEntered?.Invoke(rec.NetId, kind, rec.SubType);
                return;
            }

            Entity entity;
            if (!World.TryGetByNetworkId(rec.NetId, out entity))
            {
                entity = World.CreateEntity();
                World.Set(entity, new NetworkIdentity(rec.NetId, kind, rec.SubType, false));
                World.RegisterNetworkEntity(rec.NetId, entity);
            }

            World.Set(entity, new Transform2D(pos, rec.AimRad));
            World.Set(entity, new Velocity2D(vel));
            World.Set(entity, new FacingState(
                Vec2.FromAngle(rec.AimRad),
                (rec.Flags & EntitySnapshotFlags.FlipX) != 0,
                (rec.Flags & EntitySnapshotFlags.IsMoving) != 0));

            if (!string.IsNullOrEmpty(rec.Label))
            {
                World.EntityLabels[rec.NetId] = rec.Label;
            }

            switch (kind)
            {
                case EntityKind.Player:
                    World.Set(entity, new PlayerTag(rec.NetId));
                    World.Set(entity, new Collider2DData(PlayerMovementSystem.DefaultPlayerRadius, true, false));
                    var vitals = SurvivorVitals.CreateDefault();
                    vitals.Health = rec.Hp;
                    vitals.MaxHealth = rec.MaxHp > 0f ? rec.MaxHp : 100f;
                    vitals.RunState = (rec.Flags & EntitySnapshotFlags.IsDead) != 0 ? SurvivorRunState.Dead : SurvivorRunState.Alive;
                    World.Set(entity, in vitals);
                    var wpn = WeaponInventory.CreateDefault();
                    wpn.ActiveSlot = rec.WeaponSlot;
                    World.Set(entity, in wpn);
                    break;

                case EntityKind.Mutant:
                    MutantKind mutantKind = (MutantKind)rec.SubType;
                    MutantAI ai = MutantAI.Create(mutantKind, pos);
                    ai.IsDead = (rec.Flags & EntitySnapshotFlags.IsDead) != 0;
                    World.Set(entity, in ai);
                    World.Set(entity, new HealthData(rec.MaxHp > 0f ? rec.MaxHp : 75f) { Current = rec.Hp });
                    break;

                case EntityKind.Projectile:
                    World.Set(entity, new ProjectileData { WeaponSlot = rec.SubType, Speed = vel.Magnitude });
                    break;

                case EntityKind.Loot:
                    LootKind lootKind = (LootKind)rec.SubType;
                    byte extraSub = rec.WeaponSlot >= 0 ? (byte)rec.WeaponSlot : (byte)0;
                    LootItem loot = LootItem.Create(lootKind, extraSub, 1);
                    loot.IsAvailable = (rec.Flags & EntitySnapshotFlags.IsAvailable) != 0;
                    World.Set(entity, in loot);
                    break;
            }

            if (!_remoteBuffers.TryGetValue(rec.NetId, out RemoteEntityBuffer buf))
            {
                buf = new RemoteEntityBuffer();
                _remoteBuffers[rec.NetId] = buf;
            }

            buf.NetId = rec.NetId;
            buf.Kind = kind;
            buf.SubType = rec.SubType;
            buf.MaxHp = rec.MaxHp > 0f ? rec.MaxHp : 100f;
            buf.Label = rec.Label ?? string.Empty;
            buf.SampleCount = 0;
            buf.Push(new SnapshotSample
            {
                ReceiveTime = currentTime,
                ServerTick = serverTick,
                Position = pos,
                Velocity = vel,
                AimRad = rec.AimRad,
                Hp = rec.Hp,
                Flags = rec.Flags,
                WeaponSlot = rec.WeaponSlot
            });

            TrackActiveNetId(rec.NetId);
            OnEntityEntered?.Invoke(rec.NetId, kind, rec.SubType);
        }

        private void ApplyUpdatedRecord(in EntityStateRecord rec, uint serverTick, uint lastProcessedInputSeq, float currentTime)
        {
            Vec2 pos = new Vec2(rec.X, rec.Y);
            Vec2 vel = new Vec2(rec.Vx, rec.Vy);

            if (rec.NetId == LocalPlayerNetId)
            {
                bool isAlive = (rec.Flags & EntitySnapshotFlags.IsDead) == 0 && LocalVitals.RunState == SurvivorRunState.Alive;
                Prediction.Reconcile(World, LocalPlayerEntity, WorldCollision, lastProcessedInputSeq, pos, vel, rec.AimRad, isAlive);
                if (World.Has<Transform2D>(LocalPlayerEntity))
                {
                    Vec2 reconciled = World.Get<Transform2D>(LocalPlayerEntity).Position;
                    _currLocalPredictedPos = reconciled;
                    if (!isAlive)
                    {
                        _prevLocalPredictedPos = reconciled;
                    }
                }
                return;
            }

            if (World.TryGetByNetworkId(rec.NetId, out Entity entity))
            {
                World.Set(entity, new Transform2D(pos, rec.AimRad));
                World.Set(entity, new Velocity2D(vel));
                World.Set(entity, new FacingState(
                    Vec2.FromAngle(rec.AimRad),
                    (rec.Flags & EntitySnapshotFlags.FlipX) != 0,
                    (rec.Flags & EntitySnapshotFlags.IsMoving) != 0));

                if (World.Has<HealthData>(entity))
                {
                    ref HealthData hp = ref World.Get<HealthData>(entity);
                    hp.Current = rec.Hp;
                }

                if (World.Has<MutantAI>(entity))
                {
                    ref MutantAI ai = ref World.Get<MutantAI>(entity);
                    ai.IsDead = (rec.Flags & EntitySnapshotFlags.IsDead) != 0;
                }

                if (World.Has<LootItem>(entity))
                {
                    ref LootItem loot = ref World.Get<LootItem>(entity);
                    loot.IsAvailable = (rec.Flags & EntitySnapshotFlags.IsAvailable) != 0;
                }

                if (World.Has<WeaponInventory>(entity))
                {
                    ref WeaponInventory wpn = ref World.Get<WeaponInventory>(entity);
                    wpn.ActiveSlot = rec.WeaponSlot;
                }
            }

            if (_remoteBuffers.TryGetValue(rec.NetId, out RemoteEntityBuffer buf))
            {
                buf.Push(new SnapshotSample
                {
                    ReceiveTime = currentTime,
                    ServerTick = serverTick,
                    Position = pos,
                    Velocity = vel,
                    AimRad = rec.AimRad,
                    Hp = rec.Hp,
                    Flags = rec.Flags,
                    WeaponSlot = rec.WeaponSlot
                });
            }
        }

        private void ApplyExitedNetId(uint netId)
        {
            if (netId == LocalPlayerNetId)
            {
                return;
            }

            if (World.TryGetByNetworkId(netId, out Entity entity))
            {
                World.DestroyDeferred(entity);
            }

            _remoteBuffers.Remove(netId);
            if (_activeNetIdSet.Remove(netId))
            {
                _activeNetIds.Remove(netId);
            }

            OnEntityExited?.Invoke(netId);
        }

        private void HandleCombatEvents(in S2C_CombatEvents msg)
        {
            if (World == null || msg.Events == null)
            {
                return;
            }

            World.ClearFrameEvents();
            for (int i = 0; i < msg.Events.Length; i++)
            {
                CombatEvent ev = msg.Events[i];
                if (ev.Type == CombatEventType.EntityDied &&
                    ev.SourceNetId == LocalPlayerNetId &&
                    ev.TargetNetId != LocalPlayerNetId)
                {
                    LocalKills++;
                }

                World.FrameEvents.Add(ev);
                OnCombatEvent?.Invoke(ev);
            }
        }

        private void HandlePong(in S2C_Pong pong)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            float sampleRtt = MathF.Max(0f, nowMs - pong.ClientTimestampMs);
            if (!_hasRttSample)
            {
                RttMs = sampleRtt;
                _hasRttSample = true;
            }
            else
            {
                RttMs = (RttMs * 0.8f) + (sampleRtt * 0.2f);
            }
        }

        private void HandleServerNotice(in S2C_ServerNotice notice, float currentTime)
        {
            LastServerNoticeSeverity = notice.Severity;
            LastServerNotice = notice.Message ?? string.Empty;
            LastServerNoticeTime = currentTime;
            OnServerNotice?.Invoke(notice.Severity, LastServerNotice);
        }

        private Entity CreateLocalPlayerEntity(uint netId, Vec2 spawnPos)
        {
            Entity entity = World.CreateEntity();
            World.Set(entity, new NetworkIdentity(netId, EntityKind.Player, 0, false));
            World.Set(entity, new PlayerTag(netId));
            World.Set(entity, new Transform2D(spawnPos, 0f));
            World.Set(entity, new Velocity2D(Vec2.Zero));
            World.Set(entity, new Collider2DData(PlayerMovementSystem.DefaultPlayerRadius, true, false));
            World.Set(entity, new FacingState(Vec2.Right, false, false));
            World.Set(entity, PlayerInputState.CreateDefault());
            World.Set(entity, SurvivorVitals.CreateDefault());
            World.Set(entity, SurvivorInventory.CreateDefault());
            World.Set(entity, WeaponInventory.CreateDefault());
            World.RegisterNetworkEntity(netId, entity);
            TrackActiveNetId(netId);
            return entity;
        }

        private void SyncLocalVitalsIntoEcs(in LocalPlayerVitalsDto dto)
        {
            if (!World.IsAlive(LocalPlayerEntity))
            {
                return;
            }

            if (World.Has<SurvivorVitals>(LocalPlayerEntity))
            {
                ref SurvivorVitals v = ref World.Get<SurvivorVitals>(LocalPlayerEntity);
                v.Health = dto.Health;
                v.MaxHealth = dto.MaxHealth > 0f ? dto.MaxHealth : 100f;
                v.Hunger = dto.Hunger;
                v.Thirst = dto.Thirst;
                v.Radiation = dto.Radiation;
                v.Stamina = dto.Stamina;
                v.StatusFlags = dto.StatusFlags;
                v.RunState = dto.RunState;
            }

            if (World.Has<SurvivorInventory>(LocalPlayerEntity))
            {
                ref SurvivorInventory inv = ref World.Get<SurvivorInventory>(LocalPlayerEntity);
                inv.ResourcesCollected = dto.Resources;
                inv.TargetResources = dto.TargetResources;
                inv.UnlockedWeaponsMask = dto.UnlockedWeaponsMask;
                inv.Bandages = dto.Bandages;
                inv.Medkits = dto.Medkits;
                inv.Rations = dto.Rations;
                inv.WaterBottles = dto.WaterBottles;
                inv.AntiRads = dto.AntiRads;
            }

            if (World.Has<WeaponInventory>(LocalPlayerEntity))
            {
                ref WeaponInventory wpn = ref World.Get<WeaponInventory>(LocalPlayerEntity);
                wpn.ActiveSlot = dto.ActiveWeaponSlot;
                wpn.FireCooldown = dto.FireCooldown;
                if (dto.ActiveWeaponSlot >= 0 && dto.ActiveWeaponSlot < WeaponCatalog.Count)
                {
                    wpn.SetAmmo(dto.ActiveWeaponSlot, dto.CurrentAmmo);
                    wpn.SetReserve(dto.ActiveWeaponSlot, dto.ReserveAmmo);
                }
            }
        }

        private void TrackActiveNetId(uint netId)
        {
            if (_activeNetIdSet.Add(netId))
            {
                _activeNetIds.Add(netId);
            }
        }

        private static void SendPacketBytes(INetworkClientTransport transport, byte[] data)
        {
            if (transport is WebSocketClientTransport wsTransport)
            {
                wsTransport.EnqueueSend(data);
            }
            else
            {
                _ = transport.SendAsync(data);
            }
        }

        private static float LerpAngleRadians(float a, float b, float t)
        {
            float diff = (b - a) % (MathF.PI * 2f);
            if (diff > MathF.PI) diff -= MathF.PI * 2f;
            if (diff < -MathF.PI) diff += MathF.PI * 2f;
            return a + (diff * t);
        }
    }
}
