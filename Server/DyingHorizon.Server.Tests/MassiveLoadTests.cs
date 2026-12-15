using System.Diagnostics;
using DyingHorizon.Server.Observability;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace DyingHorizon.Server.Tests;

public sealed class MassiveLoadTests
{
    private readonly ITestOutputHelper _output;

    public MassiveLoadTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [Trait("Category", "Load")]
    [InlineData(64, 5.5)]
    [InlineData(100, 5.5)]
    public async Task ConcurrentBotPlayers_MeetTickAndBandwidthBudgets(int botCount, double simulationDurationSeconds)
    {
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.MaxPlayers = Math.Max(100, botCount);
            opts.TickRateHz = 20;
            opts.ChunksX = 16;
            opts.ChunksY = 16;
            opts.AoiRadius = 28f;
            opts.PvpEnabled = false;
        });

        var bots = new TestWsClient[botCount];
        for (int i = 0; i < botCount; i++)
        {
            bots[i] = new TestWsClient();
        }

        try
        {
            Task<S2C_Welcome>[] handshakeTasks = new Task<S2C_Welcome>[botCount];
            for (int i = 0; i < botCount; i++)
            {
                int idx = i;
                handshakeTasks[i] = Task.Run(async () =>
                {
                    await bots[idx].ConnectAsync(server.WebSocketUri);
                    await bots[idx].SendHelloAsync($"Bot_{idx:D3}");
                    return await bots[idx].WaitForWelcomeAsync(TimeSpan.FromSeconds(10));
                });
            }

            S2C_Welcome[] welcomes = await Task.WhenAll(handshakeTasks);
            Assert.Equal(botCount, welcomes.Length);
            Assert.Equal(botCount, welcomes.Select(w => w.PlayerNetId).Distinct().Count());

            // Wait for all bots to finish initial spawn before measuring steady-state bandwidth.
            DateTime readyDeadline = DateTime.UtcNow.AddSeconds(5);
            while (server.Runner.ActivePlayerCount < botCount && DateTime.UtcNow < readyDeadline)
            {
                await Task.Delay(25);
            }

            Assert.Equal(botCount, server.Runner.ActivePlayerCount);

            long ticksAtStart = server.Metrics.TotalTicks;
            long[] bytesAtStart = new long[botCount];
            for (int i = 0; i < botCount; i++)
            {
                bytesAtStart[i] = bots[i].BytesReceived;
            }

            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(simulationDurationSeconds));
            var sw = Stopwatch.StartNew();

            Task[] driverTasks = new Task[botCount];
            for (int i = 0; i < botCount; i++)
            {
                int idx = i;
                driverTasks[i] = Task.Run(async () =>
                {
                    uint seq = 0u;
                    float baseAngle = (idx * 2.399963f); // Golden-angle dispersal
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));

                    try
                    {
                        while (await timer.WaitForNextTickAsync(runCts.Token))
                        {
                            seq++;
                            float angle = baseAngle + (seq * 0.06f);
                            float mx = MathF.Cos(angle);
                            float my = MathF.Sin(angle);

                            // Periodic sprint and semi-auto tap fire.
                            bool fireThisTick = ((seq + (uint)idx) % 10u) == 0u;
                            bool sprintThisTick = ((seq + (uint)idx) % 4u) == 0u;
                            byte flags = ActionFlags.None;
                            if (fireThisTick) flags |= ActionFlags.Fire;
                            if (sprintThisTick) flags |= ActionFlags.Sprint;

                            await bots[idx].SendInputAsync(new C2S_Input
                            {
                                InputSeq = seq,
                                ClientTick = seq,
                                MoveX = mx,
                                MoveY = my,
                                AimX = mx,
                                AimY = my,
                                ActionFlags = flags,
                                WeaponSlot = PlayerInputState.WeaponSlotNoChange,
                                QuickUseSlot = QuickUseSlot.None
                            }, runCts.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Normal end of load window.
                    }
                });
            }

            await Task.WhenAll(driverTasks);
            sw.Stop();

            double measuredSeconds = sw.Elapsed.TotalSeconds;
            long ticksExecuted = server.Metrics.TotalTicks - ticksAtStart;
            TickDurationSnapshot tickStats = server.Metrics.GetTickDurationStats();

            long totalDownstreamBytesDelta = 0;
            int minSnapshots = int.MaxValue;
            long maxBotBytesDelta = 0;

            for (int i = 0; i < botCount; i++)
            {
                long delta = bots[i].BytesReceived - bytesAtStart[i];
                totalDownstreamBytesDelta += delta;
                if (delta > maxBotBytesDelta) maxBotBytesDelta = delta;
                if (bots[i].SnapshotsReceived < minSnapshots) minSnapshots = bots[i].SnapshotsReceived;
            }

            double avgKbPerSecPerClient = (totalDownstreamBytesDelta / (double)botCount) / measuredSeconds / 1024.0;
            double peakKbPerSecClient = maxBotBytesDelta / measuredSeconds / 1024.0;
            int totalEntitiesDuringLoad = server.Runner.TotalEntityCount;
            int loadedChunks = server.Runner.LoadedChunkCount;

            _output.WriteLine(
                $"[{botCount} Bots | {measuredSeconds:F2}s | {ticksExecuted} ticks] " +
                $"tick p50={tickStats.P50Ms:F3}ms, p95={tickStats.P95Ms:F3}ms, max={tickStats.MaxMs:F3}ms | " +
                $"avgDown={avgKbPerSecPerClient:F2} KB/s/client (peak={peakKbPerSecClient:F2} KB/s) | " +
                $"minSnapshots={minSnapshots} | worldEntities={totalEntitiesDuringLoad} | loadedChunks={loadedChunks} | " +
                $"unhandledEx={server.Metrics.UnhandledExceptions}");

            Assert.True(ticksExecuted >= 95, $"Expected >= 95 server ticks during load window, got {ticksExecuted}.");
            Assert.True(minSnapshots >= 50, $"Expected every bot to receive >= 50 snapshots, minimum was {minSnapshots}.");
            Assert.True(tickStats.P95Ms < 25.0, $"p95 tick duration {tickStats.P95Ms:F3} ms exceeded 25 ms target (50 ms budget).");
            Assert.True(avgKbPerSecPerClient < 25.0, $"Average downstream bandwidth {avgKbPerSecPerClient:F2} KB/s exceeded 25 KB/s budget.");
            Assert.Equal(0, server.Metrics.UnhandledExceptions);
        }
        finally
        {
            await Task.WhenAll(bots.Select(b => b.DisposeAsync().AsTask()));
        }

        DateTime cleanupDeadline = DateTime.UtcNow.AddSeconds(5);
        while ((server.Runner.ActivePlayerCount > 0 || server.Runner.ConnectedSessionCount > 0) &&
               DateTime.UtcNow < cleanupDeadline)
        {
            await Task.Delay(30);
        }

        Assert.Equal(0, server.Runner.ActivePlayerCount);
        Assert.Equal(0, server.Runner.ConnectedSessionCount);
    }
}
