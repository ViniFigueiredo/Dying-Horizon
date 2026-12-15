using System.Collections.Concurrent;
using DyingHorizon.Server.Config;
using DyingHorizon.Server.Network;
using DyingHorizon.Server.Observability;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using DyingHorizon.Shared.Systems;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Server.Simulation;

// Owns the authoritative EcsWorld and client sessions; mutated only on the simulation thread.
public sealed class ServerWorldRunner
{
    public const int MaxInboundPacketsPerSessionPerTick = 16;
    private const float SpawnCrowdRadiusSq = 8.0f * 8.0f;

    private readonly ServerOptions _options;
    private readonly ServerMetrics _metrics;
    private readonly InterestManager _interestManager;
    private readonly ILogger<ServerWorldRunner> _logger;

    private readonly WorldConfig _worldConfig;
    private readonly WorldGenerator _worldGenerator;
    private readonly WorldCollision _worldCollision;
    private readonly EcsWorld _world;

    private readonly SpatialIndexSystem _spatialIndexSystem;
    private readonly PlayerMovementSystem _playerMovementSystem;
    private readonly WeaponCombatSystem _weaponCombatSystem;
    private readonly ProjectileSystem _projectileSystem;
    private readonly MutantAISystem _mutantAISystem;
    private readonly LootAndPickupSystem _lootAndPickupSystem;
    private SurvivalVitalsSystem _survivalVitalsSystem = null!;

    private readonly ConcurrentQueue<ClientSession> _pendingJoins = new();
    private readonly ConcurrentQueue<uint> _pendingDisconnects = new();
    private readonly ConcurrentQueue<Action<ServerWorldRunner>> _pendingSimActions = new();

    private readonly List<ClientSession> _sessions = new(128);
    private readonly Dictionary<uint, ClientSession> _sessionsById = new(128);
    private readonly HashSet<uint> _disconnectSet = new(64);
    private readonly PacketWriter _controlWriter = new(512);

    private Vec2[] _spawnPoints = Array.Empty<Vec2>();
    private int _nextSpawnStartIndex;
    private int _nextSessionId;
    private int _connectedSlots;

    private volatile bool _isReady;
    private int _activePlayerCount;
    private int _totalEntityCount;
    private int _loadedChunkCount;
    private long _currentTick;
    private float _worldTimeOfDay = EcsWorld.InitialWorldTimeOfDay;

    public ServerWorldRunner(
        ServerOptions options,
        ServerMetrics metrics,
        InterestManager interestManager,
        ILogger<ServerWorldRunner> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _interestManager = interestManager ?? throw new ArgumentNullException(nameof(interestManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _worldConfig = _options.ToWorldConfig();
        _worldGenerator = new WorldGenerator(_worldConfig);
        _worldCollision = new WorldCollision(_worldGenerator);
        _world = new EcsWorld(
            isServer: true,
            fixedDeltaTime: 1.0f / _options.TickRateHz,
            spatialCellSize: 8.0f,
            rngSeed: _options.WorldSeed);

        _spatialIndexSystem = new SpatialIndexSystem();
        _playerMovementSystem = new PlayerMovementSystem(_worldCollision);
        _weaponCombatSystem = new WeaponCombatSystem(_worldCollision, _options.PvpEnabled);
        _projectileSystem = new ProjectileSystem(_worldCollision, _options.PvpEnabled);
        _mutantAISystem = new MutantAISystem(_worldCollision);
        _lootAndPickupSystem = new LootAndPickupSystem();
    }

    public ServerOptions Options => _options;
    public WorldConfig WorldConfig => _worldConfig;
    public WorldGenerator WorldGenerator => _worldGenerator;
    public WorldCollision WorldCollision => _worldCollision;
    public EcsWorld World => _world;
    public Vec2[] SpawnPoints => _spawnPoints;

    public bool IsReady => _isReady;
    public int ActivePlayerCount => Volatile.Read(ref _activePlayerCount);
    public int ConnectedSessionCount => Volatile.Read(ref _connectedSlots);
    public int TotalEntityCount => Volatile.Read(ref _totalEntityCount);
    public int LoadedChunkCount => Volatile.Read(ref _loadedChunkCount);
    public uint CurrentTick => (uint)Interlocked.Read(ref _currentTick);
    public float WorldTimeOfDay => Volatile.Read(ref _worldTimeOfDay);

    public void InitializeWorld()
    {
        if (_isReady)
        {
            return;
        }

        var mutantAnchors = new List<ChunkSpawnAnchor>(512);
        var lootAnchors = new List<ChunkSpawnAnchor>(512);

        int chunksLoaded = 0;
        for (int cy = 0; cy < _worldConfig.ChunksY; cy++)
        {
            for (int cx = 0; cx < _worldConfig.ChunksX; cx++)
            {
                WorldChunk chunk = _worldGenerator.GenerateChunk(cx, cy);
                _worldCollision.PreloadChunk(chunk);
                chunksLoaded++;

                ChunkSpawnAnchor[] anchors = chunk.SpawnAnchors;
                for (int i = 0; i < anchors.Length; i++)
                {
                    if (anchors[i].Kind == EntityKind.Mutant)
                    {
                        mutantAnchors.Add(anchors[i]);
                    }
                    else if (anchors[i].Kind == EntityKind.Loot)
                    {
                        lootAnchors.Add(anchors[i]);
                    }
                }
            }
        }

        _spawnPoints = _worldGenerator.GetPlayerSpawnPoints(32);
        _survivalVitalsSystem = new SurvivalVitalsSystem(_worldGenerator, _spawnPoints);

        int spawnedMutants = SpawnCappedAnchors(mutantAnchors, _options.MaxMutantEntities, SpawnMutantFromAnchor);
        int spawnedLoot = SpawnCappedAnchors(lootAnchors, _options.MaxLootEntities, SpawnLootFromAnchor);

        _spatialIndexSystem.Update(_world, 0f);

        Volatile.Write(ref _loadedChunkCount, chunksLoaded);
        Volatile.Write(ref _totalEntityCount, _world.AliveEntityCount);
        Volatile.Write(ref _worldTimeOfDay, _world.WorldTimeOfDay);
        _isReady = true;

        _logger.LogInformation(
            "World initialized: seed={Seed}, chunks={ChunksX}x{ChunksY} ({LoadedChunks} loaded), spawnPoints={Spawns}, mutants={Mutants}, loot={Loot}, totalEntities={TotalEntities}.",
            _worldConfig.Seed,
            _worldConfig.ChunksX,
            _worldConfig.ChunksY,
            chunksLoaded,
            _spawnPoints.Length,
            spawnedMutants,
            spawnedLoot,
            _world.AliveEntityCount);
    }

    // Thread-safe admission control called from ASP.NET Core request threads.
    public bool TryAcceptConnection(IConnection connection, out ClientSession? session)
    {
        ArgumentNullException.ThrowIfNull(connection);

        while (true)
        {
            int current = Volatile.Read(ref _connectedSlots);
            if (current >= _options.MaxPlayers)
            {
                _metrics.RecordConnectionRejected();
                session = null;
                return false;
            }

            if (Interlocked.CompareExchange(ref _connectedSlots, current + 1, current) == current)
            {
                break;
            }
        }

        uint sessionId = unchecked((uint)Interlocked.Increment(ref _nextSessionId));
        if (sessionId == 0u)
        {
            sessionId = unchecked((uint)Interlocked.Increment(ref _nextSessionId));
        }

        session = new ClientSession(sessionId, connection);
        if (connection is WebSocketConnection wsConn)
        {
            ClientSession capturedSession = session;
            wsConn.OnOutboundDropped = () => capturedSession.MarkNeedsFullResync();
        }

        _metrics.RecordConnectionAccepted();
        _pendingJoins.Enqueue(session);
        return true;
    }

    public void NotifyDisconnected(uint sessionId)
    {
        if (sessionId != 0u)
        {
            _pendingDisconnects.Enqueue(sessionId);
        }
    }

    // Runs on the simulation thread at the start of the next tick.
    internal void EnqueueSimulationAction(Action<ServerWorldRunner> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _pendingSimActions.Enqueue(action);
    }

    public void StepTick()
    {
        if (!_isReady)
        {
            return;
        }

        while (_pendingJoins.TryDequeue(out ClientSession? joined))
        {
            _sessions.Add(joined);
            _sessionsById[joined.SessionId] = joined;
        }

        for (int i = 0; i < _sessions.Count; i++)
        {
            ClientSession session = _sessions[i];
            int drained = 0;
            while (drained < MaxInboundPacketsPerSessionPerTick &&
                   session.Connection.TryDequeueReceived(out byte[] payload))
            {
                drained++;
                ProcessInboundPacket(session, payload);
                if (session.DisconnectRequested)
                {
                    break;
                }
            }
        }

        ProcessDisconnects();

        while (_pendingSimActions.TryDequeue(out Action<ServerWorldRunner>? simAction))
        {
            simAction(this);
        }

        _world.ClearFrameEvents();
        _world.CurrentTick++;
        _world.SimulationTime += _world.FixedDeltaTime;
        float dt = _world.FixedDeltaTime;

        // Run shared ECS systems in simulation order, then refresh spatial index for snapshots.
        _spatialIndexSystem.Update(_world, dt);
        _playerMovementSystem.Update(_world, dt);
        _weaponCombatSystem.Update(_world, dt);
        _projectileSystem.Update(_world, dt);
        _mutantAISystem.Update(_world, dt);
        _survivalVitalsSystem.Update(_world, dt);
        _lootAndPickupSystem.Update(_world, dt);
        _spatialIndexSystem.Update(_world, dt);
        _world.FlushDestroyed();

        int handshakedCount = 0;
        for (int i = 0; i < _sessions.Count; i++)
        {
            if (_sessions[i].IsHandshaked && _sessions[i].Connection.IsOpen)
            {
                handshakedCount++;
            }
        }

        _interestManager.BuildAndEnqueueSnapshots(_world, _sessions, handshakedCount);

        Volatile.Write(ref _activePlayerCount, handshakedCount);
        Volatile.Write(ref _totalEntityCount, _world.AliveEntityCount);
        Volatile.Write(ref _worldTimeOfDay, _world.WorldTimeOfDay);
        Interlocked.Exchange(ref _currentTick, _world.CurrentTick);
    }

    private void ProcessInboundPacket(ClientSession session, byte[] payload)
    {
        if (!ProtocolCodec.TryPeekPacketType(payload, out PacketType packetType))
        {
            return;
        }

        var reader = new PacketReader(payload);
        switch (packetType)
        {
            case PacketType.C2S_Hello:
                if (ProtocolCodec.TryReadHello(ref reader, out C2S_Hello hello))
                {
                    HandleHello(session, in hello);
                }
                break;

            case PacketType.C2S_Input:
                if (ProtocolCodec.TryReadInput(ref reader, out C2S_Input input))
                {
                    HandleInput(session, in input);
                }
                break;

            case PacketType.C2S_Ping:
                if (ProtocolCodec.TryReadPing(ref reader, out C2S_Ping ping))
                {
                    HandlePing(session, in ping);
                }
                break;

            case PacketType.C2S_Disconnect:
                if (ProtocolCodec.TryReadDisconnect(ref reader, out _))
                {
                    session.DisconnectRequested = true;
                    session.Connection.Close();
                }
                break;
        }
    }

    private void HandleHello(ClientSession session, in C2S_Hello hello)
    {
        if (hello.ProtocolVersion != ProtocolConstants.ProtocolVersion)
        {
            SendServerNotice(
                session.Connection,
                NoticeSeverity.Error,
                $"Protocol version mismatch. Server expects v{ProtocolConstants.ProtocolVersion}.");
            session.DisconnectRequested = true;
            session.Connection.Close();
            return;
        }

        if (session.IsHandshaked)
        {
            return;
        }

        string displayName = SanitizeDisplayName(hello.PlayerName);
        Vec2 spawnPos = PickLeastCrowdedCoastalSpawn();

        Entity player = _world.CreateEntity();
        uint netId = _world.AllocateNetworkId();
        _world.RegisterNetworkEntity(netId, player);
        _world.EntityLabels[netId] = displayName;

        SurvivorVitals vitals = SurvivorVitals.CreateDefault();
        vitals.Stamina = 100f;
        vitals.StatusFlags = SurvivorStatusFlags.None;

        SurvivorInventory inventory = SurvivorInventory.CreateDefault();
        inventory.EnsureStarterKit();
        inventory.UnlockWeapon(WeaponCatalog.SlotPistol);

        _world.Set(player, new NetworkIdentity(netId, EntityKind.Player, 0, true));
        _world.Set(player, new Transform2D(spawnPos, 0f));
        _world.Set(player, new Velocity2D(Vec2.Zero));
        _world.Set(player, new Collider2DData(PlayerMovementSystem.DefaultPlayerRadius, true, false));
        _world.Set(player, new FacingState(Vec2.Right, false, false));
        _world.Set(player, new PlayerTag(session.SessionId, 0));
        _world.Set(player, PlayerInputState.CreateDefault());
        _world.Set(player, vitals);
        _world.Set(player, inventory);
        _world.Set(player, WeaponInventory.CreateDefault());

        session.PlayerNetId = netId;
        session.PlayerEntity = player;
        session.DisplayName = displayName;
        session.IsHandshaked = true;

        _controlWriter.Reset();
        ProtocolCodec.WriteWelcome(_controlWriter, new S2C_Welcome
        {
            ProtocolVersion = ProtocolConstants.ProtocolVersion,
            PlayerNetId = netId,
            WorldSeed = _worldConfig.Seed,
            ChunksX = (ushort)_worldConfig.ChunksX,
            ChunksY = (ushort)_worldConfig.ChunksY,
            ChunkSize = (byte)_worldConfig.ChunkSize,
            TickRateHz = (byte)_options.TickRateHz,
            ServerTick = _world.CurrentTick,
            SpawnX = spawnPos.X,
            SpawnY = spawnPos.Y
        });

        SendControlPacket(session.Connection, _controlWriter.ToArray());
    }

    private void HandleInput(ClientSession session, in C2S_Input msg)
    {
        if (!session.IsHandshaked || !_world.IsAlive(session.PlayerEntity))
        {
            return;
        }

        if (msg.InputSeq != 0u && msg.InputSeq <= session.LastProcessedInputSeq)
        {
            return;
        }

        if (msg.InputSeq > session.LastProcessedInputSeq)
        {
            session.LastProcessedInputSeq = msg.InputSeq;
        }

        ref PlayerInputState input = ref _world.Get<PlayerInputState>(session.PlayerEntity);
        input.LastInputSeq = session.LastProcessedInputSeq;
        input.MoveInput = new Vec2(msg.MoveX, msg.MoveY).ClampMagnitude(1.0f);

        Vec2 aim = new Vec2(msg.AimX, msg.AimY);
        if (aim.SqrMagnitude > 1e-4f)
        {
            input.AimDirection = aim.Normalized;
        }

        input.ActionFlags = msg.ActionFlags;

        if (msg.WeaponSlot != PlayerInputState.WeaponSlotNoChange)
        {
            input.RequestedWeaponSlot = msg.WeaponSlot;
        }

        // Latch non-zero quick-use requests so a tap between ticks is not overwritten by a subsequent 0 packet.
        if (msg.QuickUseSlot != QuickUseSlot.None)
        {
            input.QuickUseSlot = msg.QuickUseSlot;
        }
    }

    private void HandlePing(ClientSession session, in C2S_Ping ping)
    {
        _controlWriter.Reset();
        ProtocolCodec.WritePong(_controlWriter, new S2C_Pong
        {
            ClientTimestampMs = ping.ClientTimestampMs,
            ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ServerTick = _world.CurrentTick
        });

        SendControlPacket(session.Connection, _controlWriter.ToArray());
    }

    private void ProcessDisconnects()
    {
        _disconnectSet.Clear();
        while (_pendingDisconnects.TryDequeue(out uint id))
        {
            _disconnectSet.Add(id);
        }

        bool anyRemoved = false;
        for (int i = _sessions.Count - 1; i >= 0; i--)
        {
            ClientSession session = _sessions[i];
            if (!_disconnectSet.Contains(session.SessionId) &&
                !session.DisconnectRequested &&
                session.Connection.IsOpen)
            {
                continue;
            }

            _sessions.RemoveAt(i);
            _sessionsById.Remove(session.SessionId);
            Interlocked.Decrement(ref _connectedSlots);

            if (session.IsHandshaked && _world.IsAlive(session.PlayerEntity))
            {
                _world.DestroyDeferred(session.PlayerEntity);
            }

            session.Connection.Close();
            anyRemoved = true;
        }

        if (anyRemoved)
        {
            _world.FlushDestroyed();
        }
    }

    private Vec2 PickLeastCrowdedCoastalSpawn()
    {
        if (_spawnPoints.Length == 0)
        {
            return Vec2.Zero;
        }

        int bestIdx = _nextSpawnStartIndex % _spawnPoints.Length;
        int bestCrowd = int.MaxValue;

        for (int offset = 0; offset < _spawnPoints.Length; offset++)
        {
            int idx = (_nextSpawnStartIndex + offset) % _spawnPoints.Length;
            Vec2 candidate = _spawnPoints[idx];
            int crowd = CountPlayersNear(candidate, SpawnCrowdRadiusSq);
            if (crowd < bestCrowd)
            {
                bestCrowd = crowd;
                bestIdx = idx;
                if (crowd == 0)
                {
                    break;
                }
            }
        }

        _nextSpawnStartIndex = (bestIdx + 1) % _spawnPoints.Length;
        return _spawnPoints[bestIdx];
    }

    private int CountPlayersNear(Vec2 point, float radiusSq)
    {
        int count = 0;
        for (int i = 0; i < _sessions.Count; i++)
        {
            ClientSession s = _sessions[i];
            if (!s.IsHandshaked || !_world.IsAlive(s.PlayerEntity))
            {
                continue;
            }

            if (_world.TryGet(s.PlayerEntity, out Transform2D tf) &&
                Vec2.DistanceSquared(tf.Position, point) <= radiusSq)
            {
                count++;
            }
        }

        return count;
    }

    private int SpawnCappedAnchors(
        List<ChunkSpawnAnchor> anchors,
        int maxCount,
        Action<ChunkSpawnAnchor> spawner)
    {
        if (anchors.Count == 0 || maxCount <= 0)
        {
            return 0;
        }

        if (anchors.Count <= maxCount)
        {
            for (int i = 0; i < anchors.Count; i++)
            {
                spawner(anchors[i]);
            }

            return anchors.Count;
        }

        // Even stride sampling keeps all biomes populated when anchor count exceeds cap.
        double step = (double)anchors.Count / maxCount;
        for (int i = 0; i < maxCount; i++)
        {
            int idx = Math.Min(anchors.Count - 1, (int)(i * step));
            spawner(anchors[idx]);
        }

        return maxCount;
    }

    private void SpawnMutantFromAnchor(ChunkSpawnAnchor anchor)
    {
        Entity entity = _world.CreateEntity();
        uint netId = _world.AllocateNetworkId();
        _world.RegisterNetworkEntity(netId, entity);

        MutantKind kind = NormalizeMutantKind(anchor.SubType);
        MutantAI.GetStats(kind, out float maxHp, out float colliderRadius, out _, out _, out _, out _);

        _world.Set(entity, new NetworkIdentity(netId, EntityKind.Mutant, (byte)kind, true));
        _world.Set(entity, new Transform2D(anchor.Position, 0f));
        _world.Set(entity, new Velocity2D(Vec2.Zero));
        _world.Set(entity, new Collider2DData(colliderRadius, true, false));
        _world.Set(entity, new FacingState(Vec2.Right, false, false));
        _world.Set(entity, new HealthData(maxHp));
        _world.Set(entity, MutantAI.Create(kind, anchor.Position));
    }

    private void SpawnLootFromAnchor(ChunkSpawnAnchor anchor)
    {
        Entity entity = _world.CreateEntity();
        uint netId = _world.AllocateNetworkId();
        _world.RegisterNetworkEntity(netId, entity);

        LootKind lootKind = NormalizeLootKind(anchor.SubType);
        byte extraSubType = lootKind == LootKind.WeaponPickup
            ? NormalizeWeaponSlot(anchor.ExtraSubType)
            : anchor.ExtraSubType;

        _world.Set(entity, new NetworkIdentity(netId, EntityKind.Loot, (byte)lootKind, true));
        _world.Set(entity, new Transform2D(anchor.Position, 0f));
        _world.Set(entity, new Collider2DData(0.55f, false, true));
        _world.Set(entity, LootItem.Create(lootKind, extraSubType, 1));
    }

    private static MutantKind NormalizeMutantKind(byte rawSubType)
    {
        return rawSubType switch
        {
            (byte)MutantKind.Walker => MutantKind.Walker,
            (byte)MutantKind.Runner => MutantKind.Runner,
            (byte)MutantKind.MilitaryZombie => MutantKind.MilitaryZombie,
            (byte)MutantKind.IrradiatedBrute => MutantKind.IrradiatedBrute,
            _ => MutantKind.Walker
        };
    }

    private static LootKind NormalizeLootKind(byte rawSubType)
    {
        return rawSubType switch
        {
            (byte)LootKind.ResourceCrate => LootKind.ResourceCrate,
            (byte)LootKind.WeaponPickup => LootKind.WeaponPickup,
            (byte)LootKind.Medkit => LootKind.Medkit,
            (byte)LootKind.Ration => LootKind.Ration,
            (byte)LootKind.AntiRad => LootKind.AntiRad,
            (byte)LootKind.Bandage => LootKind.Bandage,
            (byte)LootKind.WaterBottle => LootKind.WaterBottle,
            _ => LootKind.ResourceCrate
        };
    }

    private static byte NormalizeWeaponSlot(byte rawWeaponSlot)
    {
        return rawWeaponSlot switch
        {
            WeaponCatalog.SlotPistol => WeaponCatalog.SlotPistol,
            WeaponCatalog.SlotShotgun => WeaponCatalog.SlotShotgun,
            WeaponCatalog.SlotRifle => WeaponCatalog.SlotRifle,
            WeaponCatalog.SlotHuntingRifle => WeaponCatalog.SlotHuntingRifle,
            _ => WeaponCatalog.SlotPistol
        };
    }

    private void SendServerNotice(IConnection connection, NoticeSeverity severity, string message)
    {
        _controlWriter.Reset();
        ProtocolCodec.WriteServerNotice(_controlWriter, new S2C_ServerNotice
        {
            Severity = (byte)severity,
            Message = message
        });

        SendControlPacket(connection, _controlWriter.ToArray());
    }

    private static void SendControlPacket(IConnection connection, byte[] payload)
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

    private static string SanitizeDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Survivor";
        }

        string trimmed = raw.Trim();
        return trimmed.Length <= 24 ? trimmed : trimmed.Substring(0, 24);
    }
}
