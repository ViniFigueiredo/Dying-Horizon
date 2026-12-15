using System.Collections.Concurrent;
using System.Net.WebSockets;
using DyingHorizon.Server.Config;
using DyingHorizon.Server.Observability;
using DyingHorizon.Server.Simulation;
using DyingHorizon.Shared.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

// Live Kestrel integration and 64/100-bot real-time tick latency tests must not
// contend for CPU cores with concurrent 256-chunk world initializations in sibling classes.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DyingHorizon.Server.Tests;

internal sealed class EphemeralTestServer : IAsyncDisposable
{
    public WebApplication App { get; }
    public Uri HttpBaseUri { get; }
    public Uri WebSocketUri { get; }
    public ServerWorldRunner Runner { get; }
    public ServerMetrics Metrics { get; }
    public ServerOptions Options { get; }

    private EphemeralTestServer(WebApplication app, Uri httpBaseUri)
    {
        App = app;
        HttpBaseUri = httpBaseUri;
        WebSocketUri = new Uri($"ws://{httpBaseUri.Host}:{httpBaseUri.Port}/ws");
        Runner = app.Services.GetRequiredService<ServerWorldRunner>();
        Metrics = app.Services.GetRequiredService<ServerMetrics>();
        Options = app.Services.GetRequiredService<ServerOptions>();
    }

    public static async Task<EphemeralTestServer> StartAsync(Action<ServerOptions>? configure = null)
    {
        WebApplication app = Program.BuildApplication(
            args: new[] { "--Logging:LogLevel:Default=Warning", "--Logging:LogLevel:Microsoft=Warning" },
            configureOptions: opts =>
            {
                opts.Port = 0;
                opts.WorldSeed = 2026;
                opts.ChunksX = 16;
                opts.ChunksY = 16;
                opts.MaxPlayers = 100;
                opts.TickRateHz = 20;
                opts.AoiRadius = 28f;
                opts.PvpEnabled = false;
                configure?.Invoke(opts);
            },
            listenUrlOverride: "http://127.0.0.1:0");

        await app.StartAsync();

        string? boundUrl = app.Urls.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(boundUrl))
        {
            throw new InvalidOperationException("Kestrel failed to bind an ephemeral port.");
        }

        var server = new EphemeralTestServer(app, new Uri(boundUrl));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!server.Runner.IsReady && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        return server;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.StopAsync();
        }
        finally
        {
            await App.DisposeAsync();
        }
    }
}

internal sealed class TestWsClient : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly PacketWriter _writer = new(256);
    private readonly CancellationTokenSource _cts = new();
    private Task? _receiveLoop;

    public ConcurrentQueue<S2C_Welcome> Welcomes { get; } = new();
    public ConcurrentQueue<S2C_WorldSnapshot> Snapshots { get; } = new();
    public ConcurrentQueue<S2C_CombatEvents> CombatEvents { get; } = new();
    public ConcurrentQueue<S2C_Pong> Pongs { get; } = new();
    public ConcurrentQueue<S2C_ServerNotice> Notices { get; } = new();

    private long _bytesReceived;
    private int _snapshotsReceived;
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);
    public int SnapshotsReceived => Volatile.Read(ref _snapshotsReceived);
    public WebSocketState State => _ws.State;

    public async Task ConnectAsync(Uri wsUri, CancellationToken ct = default)
    {
        await _ws.ConnectAsync(wsUri, ct);
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    public Task SendHelloAsync(string name, ushort protocolVersion = ProtocolConstants.ProtocolVersion, CancellationToken ct = default)
    {
        _writer.Reset();
        ProtocolCodec.WriteHello(_writer, new C2S_Hello
        {
            ProtocolVersion = protocolVersion,
            PlayerName = name
        });
        return SendRawAsync(_writer.ToArray(), ct);
    }

    public Task SendInputAsync(in C2S_Input input, CancellationToken ct = default)
    {
        _writer.Reset();
        ProtocolCodec.WriteInput(_writer, in input);
        return SendRawAsync(_writer.ToArray(), ct);
    }

    public Task SendPingAsync(long clientTsMs, CancellationToken ct = default)
    {
        _writer.Reset();
        ProtocolCodec.WritePing(_writer, new C2S_Ping { ClientTimestampMs = clientTsMs });
        return SendRawAsync(_writer.ToArray(), ct);
    }

    public Task SendDisconnectAsync(DisconnectReason reason = DisconnectReason.ClientQuit, CancellationToken ct = default)
    {
        _writer.Reset();
        ProtocolCodec.WriteDisconnect(_writer, new C2S_Disconnect { Reason = (byte)reason });
        return SendRawAsync(_writer.ToArray(), ct);
    }

    public async Task SendRawAsync(byte[] data, CancellationToken ct = default)
    {
        if (_ws.State != WebSocketState.Open) return;
        await _ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, ct);
    }

    public async Task<S2C_Welcome> WaitForWelcomeAsync(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Welcomes.TryDequeue(out S2C_Welcome welcome))
            {
                return welcome;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("Timed out waiting for S2C_Welcome.");
    }

    public async Task<S2C_Pong> WaitForPongAsync(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Pongs.TryDequeue(out S2C_Pong pong))
            {
                return pong;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("Timed out waiting for S2C_Pong.");
    }

    public async Task<S2C_WorldSnapshot> WaitForSnapshotMatchingAsync(
        Func<S2C_WorldSnapshot, bool> predicate,
        TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            while (Snapshots.TryDequeue(out S2C_WorldSnapshot snap))
            {
                if (predicate(snap))
                {
                    return snap;
                }
            }

            await Task.Delay(15);
        }

        throw new TimeoutException("Timed out waiting for matching S2C_WorldSnapshot.");
    }

    public async Task<S2C_CombatEvents> WaitForCombatEventsMatchingAsync(
        Func<S2C_CombatEvents, bool> predicate,
        TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            while (CombatEvents.TryDequeue(out S2C_CombatEvents ev))
            {
                if (predicate(ev))
                {
                    return ev;
                }
            }

            await Task.Delay(15);
        }

        throw new TimeoutException("Timed out waiting for matching S2C_CombatEvents.");
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[65536];
        using var ms = new MemoryStream(8192);

        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    if (result.Count > 0)
                    {
                        ms.Write(buffer, 0, result.Count);
                    }
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Binary || ms.Length == 0)
                {
                    continue;
                }

                byte[] payload = ms.ToArray();
                Interlocked.Add(ref _bytesReceived, payload.Length);
                DecodePayload(payload);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
    }

    private void DecodePayload(byte[] payload)
    {
        if (!ProtocolCodec.TryPeekPacketType(payload, out PacketType type))
        {
            return;
        }

        var reader = new PacketReader(payload);
        switch (type)
        {
            case PacketType.S2C_Welcome:
                if (ProtocolCodec.TryReadWelcome(ref reader, out S2C_Welcome welcome))
                {
                    Welcomes.Enqueue(welcome);
                }
                break;

            case PacketType.S2C_WorldSnapshot:
                if (ProtocolCodec.TryReadWorldSnapshot(ref reader, out S2C_WorldSnapshot snap))
                {
                    Interlocked.Increment(ref _snapshotsReceived);
                    Snapshots.Enqueue(snap);
                }
                break;

            case PacketType.S2C_CombatEvents:
                if (ProtocolCodec.TryReadCombatEvents(ref reader, out S2C_CombatEvents events))
                {
                    CombatEvents.Enqueue(events);
                }
                break;

            case PacketType.S2C_Pong:
                if (ProtocolCodec.TryReadPong(ref reader, out S2C_Pong pong))
                {
                    Pongs.Enqueue(pong);
                }
                break;

            case PacketType.S2C_ServerNotice:
                if (ProtocolCodec.TryReadServerNotice(ref reader, out S2C_ServerNotice notice))
                {
                    Notices.Enqueue(notice);
                }
                break;
        }
    }

    public async Task CloseCleanlyAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                await SendDisconnectAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Test done", cts.Token);
            }
        }
        catch
        {
            // Ignore close race on already-closing socket.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseCleanlyAsync();
        _cts.Cancel();
        if (_receiveLoop != null)
        {
            try { await _receiveLoop; } catch { }
        }
        _ws.Dispose();
        _cts.Dispose();
    }
}
