using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading.Channels;
using DyingHorizon.Server.Observability;
using DyingHorizon.Shared.Protocol;

namespace DyingHorizon.Server.Network;

// Bounded DropOldest channels prevent slow clients from stalling the simulation loop.
public sealed class WebSocketConnection : IConnection, IDisposable
{
    public const int InboundChannelCapacity = 128;
    public const int OutboundChannelCapacity = 32;
    public const int MaxInboundFrameBytes = ProtocolConstants.MaxInboundPacketBytes;
    public const int MaxInboundPacketsPerSecond = 60;

    private readonly WebSocket _socket;
    private readonly ServerMetrics _metrics;
    private readonly ILogger? _logger;
    private readonly Channel<byte[]> _inbound;
    private readonly Channel<byte[]> _outbound;
    private readonly CancellationTokenSource _cts = new();

    private int _closed;

    // Invoked when the outbound DropOldest channel evicts an unsent frame.
    public Action? OnOutboundDropped { get; set; }

    public WebSocketConnection(WebSocket socket, ServerMetrics metrics, ILogger? logger = null)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _logger = logger;

        _inbound = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(InboundChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleWriter = true,
                SingleReader = true
            },
            itemDropped: _ => _metrics.RecordDroppedInbound());

        _outbound = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(OutboundChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleWriter = false,
                SingleReader = true
            },
            itemDropped: _ =>
            {
                _metrics.RecordDroppedOutbound();
                OnOutboundDropped?.Invoke();
            });
    }

    public bool IsOpen =>
        Volatile.Read(ref _closed) == 0 && _socket.State == WebSocketState.Open;

    public Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        if (!IsOpen || payload.IsEmpty)
        {
            return Task.CompletedTask;
        }

        byte[] copy = payload.ToArray();
        EnqueueSendBuffer(copy);
        return Task.CompletedTask;
    }

    public void EnqueueSendBuffer(byte[] payload)
    {
        if (!IsOpen || payload.Length == 0)
        {
            return;
        }

        if (!_outbound.Writer.TryWrite(payload) && IsOpen)
        {
            _metrics.RecordDroppedOutbound();
            OnOutboundDropped?.Invoke();
        }
    }

    public bool TryDequeueReceived(out byte[] payload)
    {
        if (_inbound.Reader.TryRead(out byte[]? msg) && msg != null)
        {
            payload = msg;
            return true;
        }

        payload = Array.Empty<byte>();
        return false;
    }

    public async Task RunAsync(CancellationToken externalCancellation)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, externalCancellation);
        CancellationToken ct = linkedCts.Token;

        Task sendTask = RunSendLoopAsync(ct);
        Task receiveTask = RunReceiveLoopAsync(ct);

        try
        {
            // Stop the other loop as soon as either exits.
            await Task.WhenAny(sendTask, receiveTask).ConfigureAwait(false);
        }
        finally
        {
            Close();
            try
            {
                await Task.WhenAll(sendTask, receiveTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected during clean shutdown.
            }
            catch (WebSocketException)
            {
                // Expected on abrupt remote socket termination.
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "WebSocketConnection teardown error.");
            }
        }
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _outbound.Writer.TryComplete();
        _inbound.Writer.TryComplete();

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if already disposed.
        }
    }

    private async Task RunReceiveLoopAsync(CancellationToken ct)
    {
        // Extra byte lets us detect frames exceeding MaxInboundFrameBytes without unbounded reads.
        byte[] buffer = new byte[MaxInboundFrameBytes + 1];

        long windowStartTimestamp = Stopwatch.GetTimestamp();
        int packetsInWindow = 0;

        try
        {
            while (!ct.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                int totalBytes = 0;
                WebSocketReceiveResult? result = null;
                bool frameTooLarge = false;

                do
                {
                    int remaining = buffer.Length - totalBytes;
                    if (remaining <= 0)
                    {
                        frameTooLarge = true;
                        break;
                    }

                    result = await _socket.ReceiveAsync(
                        new ArraySegment<byte>(buffer, totalBytes, remaining),
                        ct).ConfigureAwait(false);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await TrySendCloseAckAsync(WebSocketCloseStatus.NormalClosure, "Closed by client").ConfigureAwait(false);
                        return;
                    }

                    totalBytes += result.Count;
                    if (totalBytes > MaxInboundFrameBytes)
                    {
                        frameTooLarge = true;
                        break;
                    }
                }
                while (!result.EndOfMessage);

                if (frameTooLarge)
                {
                    _logger?.LogWarning("Closing WebSocket connection: inbound frame exceeded {MaxBytes} bytes.", MaxInboundFrameBytes);
                    await TrySendCloseAckAsync(WebSocketCloseStatus.MessageTooBig, "Frame exceeds 4096 bytes").ConfigureAwait(false);
                    return;
                }

                if (result == null || result.MessageType != WebSocketMessageType.Binary || totalBytes <= 0)
                {
                    continue;
                }

                // 1-second sliding window rate limit.
                long now = Stopwatch.GetTimestamp();
                double elapsedSec = (now - windowStartTimestamp) / (double)Stopwatch.Frequency;
                if (elapsedSec >= 1.0)
                {
                    windowStartTimestamp = now;
                    packetsInWindow = 0;
                }

                packetsInWindow++;
                if (packetsInWindow > MaxInboundPacketsPerSecond)
                {
                    _metrics.RecordRateLimited();
                    continue;
                }

                _metrics.RecordBytesReceived(totalBytes);
                _metrics.RecordPacketReceived();

                byte[] payload = new byte[totalBytes];
                Buffer.BlockCopy(buffer, 0, payload, 0, totalBytes);

                if (!_inbound.Writer.TryWrite(payload))
                {
                    _metrics.RecordDroppedInbound();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
        catch (WebSocketException)
        {
            // Remote aborted connection.
        }
    }

    private async Task RunSendLoopAsync(CancellationToken ct)
    {
        try
        {
            while (await _outbound.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (_outbound.Reader.TryRead(out byte[]? payload))
                {
                    if (_socket.State != WebSocketState.Open)
                    {
                        return;
                    }

                    await _socket.SendAsync(
                        new ArraySegment<byte>(payload),
                        WebSocketMessageType.Binary,
                        endOfMessage: true,
                        ct).ConfigureAwait(false);

                    _metrics.RecordBytesSent(payload.Length);
                    _metrics.RecordPacketSent();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
        catch (WebSocketException)
        {
            // Remote closed before send completed.
        }
    }

    private async Task TrySendCloseAckAsync(WebSocketCloseStatus status, string description)
    {
        try
        {
            if (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await _socket.CloseOutputAsync(status, description, closeCts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore errors while acknowledging socket close.
        }
    }

    public void Dispose()
    {
        Close();
        _cts.Dispose();
    }
}
