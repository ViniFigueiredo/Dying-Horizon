using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using Xunit;

namespace DyingHorizon.Server.Tests;

public sealed class ServerIntegrationTests
{
    [Fact]
    public async Task HttpObservabilityEndpoints_Return200WithValidPayloads()
    {
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync();
        using var http = new HttpClient { BaseAddress = server.HttpBaseUri };

        // Wait a few ticks so tick metrics collect samples.
        await Task.Delay(150);

        HttpResponseMessage healthResp = await http.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
        using (JsonDocument healthDoc = JsonDocument.Parse(await healthResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("ok", healthDoc.RootElement.GetProperty("status").GetString());
            Assert.True(healthDoc.RootElement.GetProperty("tick").GetUInt32() > 0u);
        }

        HttpResponseMessage readyResp = await http.GetAsync("/readyz");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);
        using (JsonDocument readyDoc = JsonDocument.Parse(await readyResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("ready", readyDoc.RootElement.GetProperty("status").GetString());
            Assert.Equal(256, readyDoc.RootElement.GetProperty("loadedChunks").GetInt32());
            Assert.True(readyDoc.RootElement.GetProperty("totalEntities").GetInt32() > 100);
        }

        HttpResponseMessage statusResp = await http.GetAsync("/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using (JsonDocument statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync()))
        {
            JsonElement root = statusDoc.RootElement;
            Assert.Equal(2026, root.GetProperty("seed").GetInt32());
            Assert.Equal(16, root.GetProperty("chunksX").GetInt32());
            Assert.Equal(16, root.GetProperty("chunksY").GetInt32());
            Assert.Equal(0, root.GetProperty("activePlayers").GetInt32());
            Assert.Equal(100, root.GetProperty("maxPlayers").GetInt32());
            Assert.Equal(256, root.GetProperty("loadedChunks").GetInt32());
            Assert.True(root.GetProperty("totalEntities").GetInt32() > 100);
            double worldTimeOfDay = root.GetProperty("worldTimeOfDay").GetDouble();
            Assert.InRange(worldTimeOfDay, 0.0, 1.0);
            Assert.True(root.GetProperty("uptimeSeconds").GetDouble() >= 0.0);
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("version").GetString()));
        }

        HttpResponseMessage metricsResp = await http.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResp.StatusCode);
        string metricsBody = await metricsResp.Content.ReadAsStringAsync();
        Assert.Contains("dh_active_players 0", metricsBody);
        Assert.Contains("dh_total_entities ", metricsBody);
        Assert.Contains("dh_tick_duration_ms_p50 ", metricsBody);
        Assert.Contains("dh_tick_duration_ms_p95 ", metricsBody);
        Assert.Contains("dh_tick_duration_ms_max ", metricsBody);
        Assert.Contains("dh_bytes_sent_total ", metricsBody);
        Assert.Contains("dh_bytes_received_total ", metricsBody);
        Assert.Contains("dh_dropped_outbound_packets_total ", metricsBody);
    }

    [Fact]
    public async Task TwoClients_HandshakeVisibilityMovementCombatPingAoiIsolationAndDisconnect()
    {
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync();

        await using var clientA = new TestWsClient();
        await using var clientB = new TestWsClient();

        await clientA.ConnectAsync(server.WebSocketUri);
        await clientB.ConnectAsync(server.WebSocketUri);

        await clientA.SendHelloAsync("Alice");
        await clientB.SendHelloAsync("Bob");

        S2C_Welcome welcomeA = await clientA.WaitForWelcomeAsync(TimeSpan.FromSeconds(3));
        S2C_Welcome welcomeB = await clientB.WaitForWelcomeAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(2, ProtocolConstants.ProtocolVersion);
        Assert.Equal(ProtocolConstants.ProtocolVersion, welcomeA.ProtocolVersion);
        Assert.Equal(welcomeA.WorldSeed, welcomeB.WorldSeed);
        Assert.Equal(16, welcomeA.ChunksX);
        Assert.Equal(16, welcomeA.ChunksY);
        Assert.Equal(20, welcomeA.TickRateHz);
        Assert.NotEqual(welcomeA.PlayerNetId, welcomeB.PlayerNetId);

        bool aSawB = false;
        bool bSawA = false;
        var aSeenLootIds = new HashSet<uint>();

        S2C_WorldSnapshot snapA1 = await clientA.WaitForSnapshotMatchingAsync(snap =>
        {
            foreach (EntitySpawnRecord rec in snap.Entered)
            {
                if (rec.NetId == welcomeB.PlayerNetId) aSawB = true;
                if (rec.Kind == (byte)EntityKind.Loot) aSeenLootIds.Add(rec.NetId);
            }
            return aSawB;
        }, TimeSpan.FromSeconds(3));

        S2C_WorldSnapshot snapB1 = await clientB.WaitForSnapshotMatchingAsync(snap =>
        {
            foreach (EntitySpawnRecord rec in snap.Entered)
            {
                if (rec.NetId == welcomeA.PlayerNetId) bSawA = true;
            }
            return bSawA;
        }, TimeSpan.FromSeconds(3));

        Assert.True(aSawB);
        Assert.True(bSawA);
        Assert.Equal(2, snapA1.OnlinePlayerCount);
        Assert.Equal(2, snapB1.OnlinePlayerCount);
        Assert.InRange(snapA1.WorldTimeOfDay, 0f, 1f);
        Assert.True(snapA1.LocalVitals.Bandages >= 1);
        Assert.True(snapA1.LocalVitals.Rations >= 1);
        Assert.True(snapA1.LocalVitals.WaterBottles >= 1);
        Assert.True(snapA1.LocalVitals.Stamina > 0f);

        // Static unchanged loot crates should not emit updates on subsequent ticks.
        if (aSeenLootIds.Count > 0)
        {
            S2C_WorldSnapshot nextSnapA = await clientA.WaitForSnapshotMatchingAsync(
                snap => snap.ServerTick > snapA1.ServerTick + 2,
                TimeSpan.FromSeconds(3));

            foreach (EntityStateRecord upd in nextSnapA.Updated)
            {
                Assert.DoesNotContain(upd.NetId, aSeenLootIds);
            }
        }

        long pingTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await clientA.SendPingAsync(pingTs);
        S2C_Pong pong = await clientA.WaitForPongAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(pingTs, pong.ClientTimestampMs);
        Assert.True(pong.ServerTick > 0u);

        Vec2 toCenter = (Vec2.Zero - new Vec2(welcomeA.SpawnX, welcomeA.SpawnY)).Normalized;
        uint seq = 0u;
        for (int i = 0; i < 6; i++)
        {
            seq++;
            await clientA.SendInputAsync(new C2S_Input
            {
                InputSeq = seq,
                ClientTick = seq,
                MoveX = toCenter.X,
                MoveY = toCenter.Y,
                AimX = toCenter.X,
                AimY = toCenter.Y,
                ActionFlags = ActionFlags.None,
                WeaponSlot = PlayerInputState.WeaponSlotNoChange,
                QuickUseSlot = QuickUseSlot.None
            });
            await Task.Delay(50);
        }

        S2C_WorldSnapshot movedSnap = await clientA.WaitForSnapshotMatchingAsync(
            snap => snap.LastProcessedInputSeq >= seq,
            TimeSpan.FromSeconds(3));

        EntityStateRecord selfMoved = Assert.Single(movedSnap.Updated, r => r.NetId == welcomeA.PlayerNetId);
        float movedDistance = Vec2.Distance(new Vec2(welcomeA.SpawnX, welcomeA.SpawnY), new Vec2(selfMoved.X, selfMoved.Y));
        Assert.True(movedDistance > 0.3f, $"Expected player A to move > 0.3 tiles, moved {movedDistance:F3}.");

        ushort ammoBefore = movedSnap.LocalVitals.CurrentAmmo;
        seq++;
        await clientA.SendInputAsync(new C2S_Input
        {
            InputSeq = seq,
            ClientTick = seq,
            MoveX = 0f,
            MoveY = 0f,
            AimX = toCenter.X,
            AimY = toCenter.Y,
            ActionFlags = ActionFlags.Fire,
            WeaponSlot = PlayerInputState.WeaponSlotNoChange,
            QuickUseSlot = QuickUseSlot.None
        });

        S2C_CombatEvents shotEvents = await clientA.WaitForCombatEventsMatchingAsync(
            ev => ev.Events.Any(e => e.Type == CombatEventType.ShotFired && e.SourceNetId == welcomeA.PlayerNetId),
            TimeSpan.FromSeconds(3));
        Assert.Contains(shotEvents.Events, e => e.Type == CombatEventType.ShotFired && e.SourceNetId == welcomeA.PlayerNetId);

        S2C_WorldSnapshot afterShotSnap = await clientA.WaitForSnapshotMatchingAsync(
            snap => snap.LastProcessedInputSeq >= seq && snap.LocalVitals.CurrentAmmo < ammoBefore,
            TimeSpan.FromSeconds(3));
        Assert.Equal((ushort)(ammoBefore - 1), afterShotSnap.LocalVitals.CurrentAmmo);

        // Move player B across the island (> 35 tiles away) to trigger AOI exit.
        Vec2 farSpawn = server.Runner.SpawnPoints[server.Runner.SpawnPoints.Length / 2];
        Assert.True(Vec2.Distance(new Vec2(selfMoved.X, selfMoved.Y), farSpawn) > 50f);

        server.Runner.EnqueueSimulationAction(r =>
        {
            if (r.World.TryGetByNetworkId(welcomeB.PlayerNetId, out Entity bEntity))
            {
                r.World.Get<Transform2D>(bEntity).Position = farSpawn;
            }
        });

        S2C_WorldSnapshot aExitSnap = await clientA.WaitForSnapshotMatchingAsync(
            snap => snap.ExitedNetIds.Contains(welcomeB.PlayerNetId),
            TimeSpan.FromSeconds(3));
        Assert.Contains(welcomeB.PlayerNetId, aExitSnap.ExitedNetIds);

        S2C_WorldSnapshot bExitSnap = await clientB.WaitForSnapshotMatchingAsync(
            snap => snap.ExitedNetIds.Contains(welcomeA.PlayerNetId),
            TimeSpan.FromSeconds(3));
        Assert.Contains(welcomeA.PlayerNetId, bExitSnap.ExitedNetIds);

        server.Runner.EnqueueSimulationAction(r =>
        {
            if (r.World.TryGetByNetworkId(welcomeB.PlayerNetId, out Entity bEntity) &&
                r.World.TryGetByNetworkId(welcomeA.PlayerNetId, out Entity aEntity))
            {
                Vec2 aPos = r.World.Get<Transform2D>(aEntity).Position;
                r.World.Get<Transform2D>(bEntity).Position = aPos + new Vec2(2.0f, 0f);
            }
        });

        await clientA.WaitForSnapshotMatchingAsync(
            snap => snap.Entered.Any(e => e.NetId == welcomeB.PlayerNetId),
            TimeSpan.FromSeconds(3));

        await clientB.CloseCleanlyAsync();

        S2C_WorldSnapshot aSawBDisconnect = await clientA.WaitForSnapshotMatchingAsync(
            snap => snap.ExitedNetIds.Contains(welcomeB.PlayerNetId),
            TimeSpan.FromSeconds(3));
        Assert.Contains(welcomeB.PlayerNetId, aSawBDisconnect.ExitedNetIds);

        await clientA.CloseCleanlyAsync();

        DateTime cleanupDeadline = DateTime.UtcNow.AddSeconds(3);
        while ((server.Runner.ActivePlayerCount > 0 || server.Runner.ConnectedSessionCount > 0) &&
               DateTime.UtcNow < cleanupDeadline)
        {
            await Task.Delay(25);
        }

        Assert.Equal(0, server.Runner.ActivePlayerCount);
        Assert.Equal(0, server.Runner.ConnectedSessionCount);
        Assert.Equal(0, server.Metrics.UnhandledExceptions);
    }

    [Fact]
    public async Task AdmissionControl_RejectsConnectionsBeyondMaxPlayers()
    {
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.MaxPlayers = 2;
        });

        await using var c1 = new TestWsClient();
        await using var c2 = new TestWsClient();

        await c1.ConnectAsync(server.WebSocketUri);
        await c2.ConnectAsync(server.WebSocketUri);
        await c1.SendHelloAsync("P1");
        await c2.SendHelloAsync("P2");
        await c1.WaitForWelcomeAsync(TimeSpan.FromSeconds(2));
        await c2.WaitForWelcomeAsync(TimeSpan.FromSeconds(2));

        using var c3 = new ClientWebSocket();
        await Assert.ThrowsAsync<WebSocketException>(async () =>
        {
            await c3.ConnectAsync(server.WebSocketUri, CancellationToken.None);
        });

        Assert.True(server.Metrics.TotalConnectionsRejected >= 1);
    }

    [Fact]
    public async Task OversizedInboundFrame_ClosesConnectionCleanly()
    {
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync();

        await using var client = new TestWsClient();
        await client.ConnectAsync(server.WebSocketUri);
        await client.SendHelloAsync("OversizeTester");
        await client.WaitForWelcomeAsync(TimeSpan.FromSeconds(2));

        // Exceeds the 4096-byte inbound frame limit.
        byte[] oversized = new byte[5000];
        oversized[0] = (byte)PacketType.C2S_Input;
        await client.SendRawAsync(oversized);

        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while ((server.Runner.ConnectedSessionCount > 0 || server.Runner.ActivePlayerCount > 0) &&
               DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.Equal(0, server.Runner.ConnectedSessionCount);
        Assert.Equal(0, server.Runner.ActivePlayerCount);
    }
}
