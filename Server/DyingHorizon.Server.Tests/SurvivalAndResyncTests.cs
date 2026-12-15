using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using DyingHorizon.Server.Config;
using DyingHorizon.Server.Network;
using DyingHorizon.Server.Observability;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using Xunit;

namespace DyingHorizon.Server.Tests;

public sealed class SurvivalAndResyncTests
{
    private sealed class RecordingConnection : IConnection
    {
        public List<byte[]> SentPackets { get; } = new();
        public bool IsOpen { get; set; } = true;

        public Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        {
            SentPackets.Add(payload.ToArray());
            return Task.CompletedTask;
        }

        public bool TryDequeueReceived(out byte[] payload)
        {
            payload = Array.Empty<byte>();
            return false;
        }

        public void Close() => IsOpen = false;
    }

    private sealed class OpenStubWebSocket : WebSocket
    {
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Dispose() { }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => Task.FromCanceled<WebSocketReceiveResult>(cancellationToken);
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static S2C_WorldSnapshot ReadLastSnapshot(RecordingConnection conn)
    {
        Assert.NotEmpty(conn.SentPackets);
        byte[] payload = conn.SentPackets[^1];
        var reader = new PacketReader(payload);
        Assert.True(ProtocolCodec.TryReadWorldSnapshot(ref reader, out S2C_WorldSnapshot snapshot));
        return snapshot;
    }

    [Fact]
    public void InterestManager_AlwaysIncludesLocalPlayerUnderAoiCap_AndNeverExitsLocalPlayer()
    {
        var options = new ServerOptions { AoiRadius = 28f };
        var interest = new InterestManager(options);
        var world = new EcsWorld(isServer: true, fixedDeltaTime: 0.05f, spatialCellSize: 8f, rngSeed: 2026);

        // Spawn more than MaxSnapshotEntities ahead of the local player so the AOI query saturates the cap.
        int crowdCount = ProtocolConstants.MaxSnapshotEntities + 64;
        var crowdEntities = new List<Entity>(crowdCount);
        for (int i = 0; i < crowdCount; i++)
        {
            Entity mutant = world.CreateEntity();
            uint netId = world.AllocateNetworkId();
            world.RegisterNetworkEntity(netId, mutant);
            Vec2 pos = new Vec2((i % 16) * 0.5f - 4f, (i / 16) * 0.5f - 4f);
            world.Set(mutant, new NetworkIdentity(netId, EntityKind.Mutant, (byte)MutantKind.Walker, true));
            world.Set(mutant, new Transform2D(pos, 0f));
            world.Set(mutant, new Velocity2D(Vec2.Zero));
            world.Set(mutant, new HealthData(65f));
            world.Set(mutant, MutantAI.Create(MutantKind.Walker, pos));
            world.SpatialGrid.Insert(mutant.Id, pos);
            crowdEntities.Add(mutant);
        }

        Entity player = world.CreateEntity();
        uint playerNetId = world.AllocateNetworkId();
        world.RegisterNetworkEntity(playerNetId, player);
        world.EntityLabels[playerNetId] = "LocalHero";
        world.Set(player, new NetworkIdentity(playerNetId, EntityKind.Player, 0, true));
        world.Set(player, new Transform2D(Vec2.Zero, 0f));
        world.Set(player, new Velocity2D(Vec2.Zero));
        world.Set(player, new FacingState(Vec2.Right, false, false));
        world.Set(player, new PlayerTag(1u, 0));
        world.Set(player, SurvivorVitals.CreateDefault());
        world.Set(player, SurvivorInventory.CreateDefault());
        world.Set(player, WeaponInventory.CreateDefault());
        world.SpatialGrid.Insert(player.Id, Vec2.Zero);

        var conn = new RecordingConnection();
        var session = new ClientSession(1u, conn)
        {
            PlayerEntity = player,
            PlayerNetId = playerNetId,
            DisplayName = "LocalHero",
            IsHandshaked = true
        };

        var sessions = new[] { session };

        world.CurrentTick = 1u;
        interest.BuildAndEnqueueSnapshots(world, sessions, 1);

        S2C_WorldSnapshot snap1 = ReadLastSnapshot(conn);
        Assert.Equal(ProtocolConstants.MaxSnapshotEntities, snap1.Entered.Length);
        Assert.Equal(playerNetId, snap1.Entered[0].NetId);
        Assert.Contains(snap1.Entered, r => r.NetId == playerNetId);
        Assert.DoesNotContain(playerNetId, snap1.ExitedNetIds);

        world.CurrentTick = 2u;
        for (int i = 0; i < crowdEntities.Count; i++)
        {
            ref Transform2D tf = ref world.Get<Transform2D>(crowdEntities[i]);
            tf.Position = new Vec2(tf.Position.X + 0.2f, tf.Position.Y);
            world.SpatialGrid.Insert(crowdEntities[i].Id, tf.Position);
        }

        interest.BuildAndEnqueueSnapshots(world, sessions, 1);
        S2C_WorldSnapshot snap2 = ReadLastSnapshot(conn);
        Assert.NotEmpty(snap2.Updated);
        Assert.Equal(playerNetId, snap2.Updated[0].NetId);
        Assert.Contains(snap2.Updated, r => r.NetId == playerNetId);
        Assert.DoesNotContain(playerNetId, snap2.ExitedNetIds);

        // Even if missing from the spatial grid, the local player should remain visible and never exit.
        world.CurrentTick = 3u;
        world.SpatialGrid.Remove(player.Id);
        interest.BuildAndEnqueueSnapshots(world, sessions, 1);
        S2C_WorldSnapshot snap3 = ReadLastSnapshot(conn);
        Assert.Contains(snap3.Updated, r => r.NetId == playerNetId);
        Assert.DoesNotContain(playerNetId, snap3.ExitedNetIds);
    }

    [Fact]
    public void OutboundChannelOverflow_TriggersFullSnapshotResync()
    {
        var options = new ServerOptions { AoiRadius = 28f };
        var interest = new InterestManager(options);
        var world = new EcsWorld(isServer: true, fixedDeltaTime: 0.05f, spatialCellSize: 8f, rngSeed: 2026);

        Entity player = world.CreateEntity();
        uint playerNetId = world.AllocateNetworkId();
        world.RegisterNetworkEntity(playerNetId, player);
        world.Set(player, new NetworkIdentity(playerNetId, EntityKind.Player, 0, true));
        world.Set(player, new Transform2D(Vec2.Zero, 0f));
        world.Set(player, new Velocity2D(Vec2.Zero));
        world.Set(player, new FacingState(Vec2.Right, false, false));
        world.Set(player, new PlayerTag(1u, 0));
        world.Set(player, SurvivorVitals.CreateDefault());
        world.Set(player, SurvivorInventory.CreateDefault());
        world.Set(player, WeaponInventory.CreateDefault());
        world.SpatialGrid.Insert(player.Id, Vec2.Zero);

        Entity zombie = world.CreateEntity();
        uint zombieNetId = world.AllocateNetworkId();
        world.RegisterNetworkEntity(zombieNetId, zombie);
        world.Set(zombie, new NetworkIdentity(zombieNetId, EntityKind.Mutant, (byte)MutantKind.Runner, true));
        world.Set(zombie, new Transform2D(new Vec2(4f, 0f), 0f));
        world.Set(zombie, new Velocity2D(Vec2.Zero));
        world.Set(zombie, new HealthData(45f));
        world.Set(zombie, MutantAI.Create(MutantKind.Runner, new Vec2(4f, 0f)));
        world.SpatialGrid.Insert(zombie.Id, new Vec2(4f, 0f));

        Entity loot = world.CreateEntity();
        uint lootNetId = world.AllocateNetworkId();
        world.RegisterNetworkEntity(lootNetId, loot);
        world.Set(loot, new NetworkIdentity(lootNetId, EntityKind.Loot, (byte)LootKind.Bandage, true));
        world.Set(loot, new Transform2D(new Vec2(-3f, 2f), 0f));
        world.Set(loot, LootItem.Create(LootKind.Bandage, 0, 1));
        world.SpatialGrid.Insert(loot.Id, new Vec2(-3f, 2f));

        var conn = new RecordingConnection();
        var session = new ClientSession(1u, conn)
        {
            PlayerEntity = player,
            PlayerNetId = playerNetId,
            IsHandshaked = true
        };
        var sessions = new[] { session };

        world.CurrentTick = 1u;
        interest.BuildAndEnqueueSnapshots(world, sessions, 1);
        S2C_WorldSnapshot snap1 = ReadLastSnapshot(conn);
        Assert.Contains(snap1.Entered, r => r.NetId == playerNetId);
        Assert.Contains(snap1.Entered, r => r.NetId == zombieNetId);
        Assert.Contains(snap1.Entered, r => r.NetId == lootNetId);

        world.CurrentTick = 2u;
        interest.BuildAndEnqueueSnapshots(world, sessions, 1);
        S2C_WorldSnapshot snap2 = ReadLastSnapshot(conn);
        Assert.Empty(snap2.Entered);

        var metrics = new ServerMetrics();
        using var stubSocket = new OpenStubWebSocket();
        using var wsConn = new WebSocketConnection(stubSocket, metrics);
        wsConn.OnOutboundDropped = () => session.MarkNeedsFullResync();

        int overflowFrames = 5;
        int totalWrites = WebSocketConnection.OutboundChannelCapacity + overflowFrames;
        for (int i = 0; i < totalWrites; i++)
        {
            wsConn.EnqueueSendBuffer(new byte[] { (byte)PacketType.S2C_WorldSnapshot, (byte)i });
        }

        Assert.True(metrics.DroppedOutboundPackets >= overflowFrames,
            $"Expected >= {overflowFrames} dropped outbound packets, got {metrics.DroppedOutboundPackets}.");
        Assert.True(session.NeedsFullResync);

        world.CurrentTick = 3u;
        interest.BuildAndEnqueueSnapshots(world, sessions, 1);
        S2C_WorldSnapshot snap3 = ReadLastSnapshot(conn);

        Assert.False(session.NeedsFullResync);
        Assert.Contains(snap3.Entered, r => r.NetId == playerNetId);
        Assert.Contains(snap3.Entered, r => r.NetId == zombieNetId);
        Assert.Contains(snap3.Entered, r => r.NetId == lootNetId);
        Assert.Empty(snap3.ExitedNetIds);
    }

    [Fact]
    public async Task SurvivalFlow_StarterKitSprintQuickUseMeleeAndTimeOfDay()
    {
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync();

        var auditTcs = new TaskCompletionSource<(int MutantCount, HashSet<MutantKind> Kinds, List<string> Errors)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        server.Runner.EnqueueSimulationAction(r =>
        {
            int count = 0;
            var kinds = new HashSet<MutantKind>();
            var errors = new List<string>();
            var mutantStore = r.World.GetStore<MutantAI>();
            ReadOnlySpan<int> mutantIds = mutantStore.DenseEntityIds;
            for (int i = 0; i < mutantIds.Length; i++)
            {
                Entity e = r.World.GetEntityById(mutantIds[i]);
                if (!r.World.IsAlive(e)) continue;
                MutantAI ai = r.World.Get<MutantAI>(e);
                NetworkIdentity net = r.World.Get<NetworkIdentity>(e);
                if (ai.Kind != MutantKind.Walker &&
                    ai.Kind != MutantKind.Runner &&
                    ai.Kind != MutantKind.MilitaryZombie &&
                    ai.Kind != MutantKind.IrradiatedBrute)
                {
                    errors.Add($"Unexpected mutant kind: {ai.Kind} (SubType={net.SubType}).");
                }

                if ((byte)ai.Kind != net.SubType)
                {
                    errors.Add($"Mutant NetworkIdentity SubType mismatch: {ai.Kind} vs {net.SubType}.");
                }

                kinds.Add(ai.Kind);
                count++;
            }

            auditTcs.SetResult((count, kinds, errors));
        });

        (int mutantCount, HashSet<MutantKind> seenMutantKinds, List<string> auditErrors) =
            await auditTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Empty(auditErrors);
        Assert.True(mutantCount > 0, "Expected enemy entities to be spawned in the world.");
        Assert.True(seenMutantKinds.Count >= 2, $"Expected multiple enemy archetypes, got {seenMutantKinds.Count}.");

        await using var client = new TestWsClient();
        await client.ConnectAsync(server.WebSocketUri);
        await client.SendHelloAsync("SurvivorTest", ProtocolConstants.ProtocolVersion);

        S2C_Welcome welcome = await client.WaitForWelcomeAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(2, welcome.ProtocolVersion);
        Assert.True(welcome.PlayerNetId > 0u);

        S2C_WorldSnapshot initialSnap = await client.WaitForSnapshotMatchingAsync(
            snap => snap.Entered.Any(e => e.NetId == welcome.PlayerNetId),
            TimeSpan.FromSeconds(3));

        Assert.True(initialSnap.LocalVitals.Bandages >= 1, "Starter kit must include >= 1 Bandage.");
        Assert.True(initialSnap.LocalVitals.Rations >= 1, "Starter kit must include >= 1 Ration.");
        Assert.True(initialSnap.LocalVitals.WaterBottles >= 1, "Starter kit must include >= 1 WaterBottle.");
        Assert.True((initialSnap.LocalVitals.UnlockedWeaponsMask & (1 << WeaponCatalog.SlotPistol)) != 0, "Pistol must be unlocked.");
        Assert.True(initialSnap.LocalVitals.Stamina >= 95f, $"Expected full initial stamina, got {initialSnap.LocalVitals.Stamina}.");
        Assert.InRange(initialSnap.WorldTimeOfDay, 0f, 1f);
        float initialTimeOfDay = initialSnap.WorldTimeOfDay;

        Vec2 toCenter = (Vec2.Zero - new Vec2(welcome.SpawnX, welcome.SpawnY)).Normalized;
        uint seq = 0u;
        for (int i = 0; i < 8; i++)
        {
            seq++;
            await client.SendInputAsync(new C2S_Input
            {
                InputSeq = seq,
                ClientTick = seq,
                MoveX = toCenter.X,
                MoveY = toCenter.Y,
                AimX = toCenter.X,
                AimY = toCenter.Y,
                ActionFlags = ActionFlags.Sprint,
                WeaponSlot = PlayerInputState.WeaponSlotNoChange,
                QuickUseSlot = QuickUseSlot.None
            });
            await Task.Delay(50);
        }

        S2C_WorldSnapshot sprintSnap = await client.WaitForSnapshotMatchingAsync(
            snap => snap.LastProcessedInputSeq >= seq && snap.LocalVitals.Stamina < 95f,
            TimeSpan.FromSeconds(3));
        Assert.True(sprintSnap.LocalVitals.Stamina < 95f, $"Expected sprint to drain stamina, got {sprintSnap.LocalVitals.Stamina}.");

        // Send QuickUseSlot.Bandage immediately followed by QuickUseSlot.None to verify input latching between ticks.
        server.Runner.EnqueueSimulationAction(r =>
        {
            if (r.World.TryGetByNetworkId(welcome.PlayerNetId, out Entity pEntity))
            {
                ref SurvivorVitals vitals = ref r.World.Get<SurvivorVitals>(pEntity);
                vitals.Health = 60f;
                vitals.StatusFlags |= SurvivorStatusFlags.Bleeding;
            }
        });

        await client.WaitForSnapshotMatchingAsync(
            snap => (snap.LocalVitals.StatusFlags & SurvivorStatusFlags.Bleeding) != 0,
            TimeSpan.FromSeconds(3));

        byte bandagesBefore = initialSnap.LocalVitals.Bandages;
        seq++;
        await client.SendInputAsync(new C2S_Input
        {
            InputSeq = seq,
            ClientTick = seq,
            MoveX = 0f,
            MoveY = 0f,
            AimX = toCenter.X,
            AimY = toCenter.Y,
            ActionFlags = ActionFlags.None,
            WeaponSlot = PlayerInputState.WeaponSlotNoChange,
            QuickUseSlot = QuickUseSlot.Bandage
        });
        seq++;
        await client.SendInputAsync(new C2S_Input
        {
            InputSeq = seq,
            ClientTick = seq,
            MoveX = 0f,
            MoveY = 0f,
            AimX = toCenter.X,
            AimY = toCenter.Y,
            ActionFlags = ActionFlags.None,
            WeaponSlot = PlayerInputState.WeaponSlotNoChange,
            QuickUseSlot = QuickUseSlot.None
        });

        S2C_CombatEvents itemEvent = await client.WaitForCombatEventsMatchingAsync(
            ev => ev.Events.Any(e =>
                e.Type == CombatEventType.ItemUsed &&
                e.SourceNetId == welcome.PlayerNetId &&
                e.SubType == QuickUseSlot.Bandage),
            TimeSpan.FromSeconds(3));
        Assert.Contains(itemEvent.Events, e => e.Type == CombatEventType.ItemUsed && e.SubType == QuickUseSlot.Bandage);

        S2C_WorldSnapshot bandagedSnap = await client.WaitForSnapshotMatchingAsync(
            snap => snap.LastProcessedInputSeq >= seq &&
                    snap.LocalVitals.Bandages < bandagesBefore &&
                    (snap.LocalVitals.StatusFlags & SurvivorStatusFlags.Bleeding) == 0,
            TimeSpan.FromSeconds(3));
        Assert.Equal((byte)(bandagesBefore - 1), bandagedSnap.LocalVitals.Bandages);
        Assert.True(bandagedSnap.LocalVitals.Health > 65f, $"Expected bandage to heal HP above 65, got {bandagedSnap.LocalVitals.Health}.");

        seq++;
        await client.SendInputAsync(new C2S_Input
        {
            InputSeq = seq,
            ClientTick = seq,
            MoveX = 0f,
            MoveY = 0f,
            AimX = toCenter.X,
            AimY = toCenter.Y,
            ActionFlags = ActionFlags.Fire,
            WeaponSlot = PlayerInputState.WeaponSlotMelee,
            QuickUseSlot = QuickUseSlot.None
        });

        S2C_CombatEvents meleeEvents = await client.WaitForCombatEventsMatchingAsync(
            ev => ev.Events.Any(e => e.Type == CombatEventType.MeleeSwing && e.SourceNetId == welcome.PlayerNetId),
            TimeSpan.FromSeconds(3));
        Assert.Contains(meleeEvents.Events, e => e.Type == CombatEventType.MeleeSwing && e.SourceNetId == welcome.PlayerNetId);
        Assert.DoesNotContain(meleeEvents.Events, e => e.Type == CombatEventType.ShotFired && e.SourceNetId == welcome.PlayerNetId);

        S2C_WorldSnapshot meleeSnap = await client.WaitForSnapshotMatchingAsync(
            snap => snap.LastProcessedInputSeq >= seq && snap.LocalVitals.ActiveWeaponSlot == PlayerInputState.WeaponSlotMelee,
            TimeSpan.FromSeconds(3));
        Assert.Equal(PlayerInputState.WeaponSlotMelee, meleeSnap.LocalVitals.ActiveWeaponSlot);
        Assert.Equal((ushort)0, meleeSnap.LocalVitals.CurrentAmmo);

        Assert.NotEqual(initialTimeOfDay, meleeSnap.WorldTimeOfDay);
        Assert.InRange(meleeSnap.WorldTimeOfDay, 0f, 1f);

        using var http = new HttpClient { BaseAddress = server.HttpBaseUri };
        HttpResponseMessage statusResp = await http.GetAsync("/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using JsonDocument statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync());
        double statusTime = statusDoc.RootElement.GetProperty("worldTimeOfDay").GetDouble();
        Assert.InRange(statusTime, 0.0, 1.0);
        Assert.True(statusTime != Math.Round(initialTimeOfDay, 4) || meleeSnap.WorldTimeOfDay > initialTimeOfDay);

        Assert.Equal(0, server.Metrics.UnhandledExceptions);
    }
}
