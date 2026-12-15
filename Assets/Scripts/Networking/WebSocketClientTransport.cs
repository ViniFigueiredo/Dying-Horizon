using System;
using System.Threading;
using System.Threading.Tasks;
using DyingHorizon.Shared.Protocol;
#if !(UNITY_WEBGL && !UNITY_EDITOR)
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
#endif

namespace DyingHorizon.Client
{
    public enum ClientConnectionState : byte
    {
        Disconnected = 0,
        Connecting = 1,
        Connected = 2,
        Reconnecting = 3,
        Error = 4
    }

    // Uses ClientWebSocket on Editor/Desktop and polls the browser .jslib WebSocket on WebGL.
    public sealed class WebSocketClientTransport : INetworkClientTransport, IDisposable
    {
        private const int MaxInboundMessageBytes = 65536;

#if UNITY_WEBGL && !UNITY_EDITOR
        private readonly byte[] _webglScratchBuffer = new byte[MaxInboundMessageBytes];
        private long _bytesSent;
        private long _bytesReceived;
        private string _lastError;
        private bool _disposed;

        public ClientConnectionState State
        {
            get
            {
                if (_disposed)
                {
                    return ClientConnectionState.Disconnected;
                }

                int nativeState = WebGlPwaBridge.WsGetState();
                switch (nativeState)
                {
                    case 1: return ClientConnectionState.Connecting;
                    case 2: return ClientConnectionState.Connected;
                    case 4:
                        RefreshLastError();
                        return ClientConnectionState.Error;
                    default:
                        RefreshLastError();
                        return ClientConnectionState.Disconnected;
                }
            }
        }

        public string LastError
        {
            get
            {
                RefreshLastError();
                return _lastError;
            }
        }

        public Uri Endpoint { get; private set; }
        public long BytesSent => _bytesSent;
        public long BytesReceived => _bytesReceived;
        public bool IsOpen => !_disposed && WebGlPwaBridge.WsGetState() == 2;

        public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default)
        {
            if (endpoint == null)
            {
                throw new ArgumentNullException(nameof(endpoint));
            }

            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(WebSocketClientTransport));
            }

            Endpoint = endpoint;
            _lastError = null;

            bool started = WebGlPwaBridge.WsConnect(endpoint.ToString());
            if (!started)
            {
                RefreshLastError();
                throw new InvalidOperationException(_lastError ?? "Failed to open browser WebSocket.");
            }

            return Task.CompletedTask;
        }

        public Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        {
            if (payload.IsEmpty || !IsOpen)
            {
                return Task.CompletedTask;
            }

            EnqueueSend(payload.ToArray());
            return Task.CompletedTask;
        }

        public void EnqueueSend(byte[] payload)
        {
            if (payload == null || payload.Length == 0 || !IsOpen)
            {
                return;
            }

            if (WebGlPwaBridge.WsSend(payload, payload.Length))
            {
                _bytesSent += payload.Length;
            }
            else
            {
                RefreshLastError();
            }
        }

        public bool TryDequeueReceived(out byte[] payload)
        {
            payload = null;
            if (_disposed)
            {
                return false;
            }

            int nextSize = WebGlPwaBridge.WsPeekNextPacketSize();
            if (nextSize <= 0)
            {
                return false;
            }

            int copied = WebGlPwaBridge.WsDequeuePacket(_webglScratchBuffer, _webglScratchBuffer.Length);
            if (copied <= 0)
            {
                return false;
            }

            if (nextSize > MaxInboundMessageBytes)
            {
                _lastError = "Inbound WebSocket frame exceeded maximum size.";
                return false;
            }

            byte[] frame = new byte[copied];
            Buffer.BlockCopy(_webglScratchBuffer, 0, frame, 0, copied);
            _bytesReceived += copied;
            payload = frame;
            return true;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            Close();
            return Task.CompletedTask;
        }

        public void Close()
        {
            WebGlPwaBridge.WsClose();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
        }

        private void RefreshLastError()
        {
            string nativeErr = WebGlPwaBridge.WsGetLastError();
            if (!string.IsNullOrEmpty(nativeErr))
            {
                _lastError = nativeErr;
            }
        }
#else
        private const int MaxOutboundQueueDepth = 64;

        private readonly ConcurrentQueue<byte[]> _inboundQueue = new ConcurrentQueue<byte[]>();
        private readonly ConcurrentQueue<byte[]> _outboundQueue = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _sendSignal = new SemaphoreSlim(0);
        private readonly object _lifecycleLock = new object();

        private ClientWebSocket _socket;
        private CancellationTokenSource _loopCts;
        private Task _receiveTask;
        private Task _sendTask;
        private volatile int _state = (int)ClientConnectionState.Disconnected;
        private long _bytesSent;
        private long _bytesReceived;
        private bool _disposed;

        public ClientConnectionState State => (ClientConnectionState)_state;
        public string LastError { get; private set; }
        public Uri Endpoint { get; private set; }
        public long BytesSent => Interlocked.Read(ref _bytesSent);
        public long BytesReceived => Interlocked.Read(ref _bytesReceived);

        public bool IsOpen
        {
            get
            {
                ClientWebSocket sock = _socket;
                return sock != null
                    && sock.State == WebSocketState.Open
                    && State == ClientConnectionState.Connected;
            }
        }

        public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default)
        {
            if (endpoint == null)
            {
                throw new ArgumentNullException(nameof(endpoint));
            }

            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(WebSocketClientTransport));
            }

            await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);

            Endpoint = endpoint;
            LastError = null;
            _state = (int)ClientConnectionState.Connecting;

            ClientWebSocket socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            CancellationTokenSource loopCts = new CancellationTokenSource();

            try
            {
                using (CancellationTokenSource connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, loopCts.Token))
                {
                    connectCts.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.ConnectAsync(endpoint, connectCts.Token).ConfigureAwait(false);
                }

                lock (_lifecycleLock)
                {
                    if (_disposed)
                    {
                        socket.Dispose();
                        loopCts.Dispose();
                        return;
                    }

                    _socket = socket;
                    _loopCts = loopCts;
                    _state = (int)ClientConnectionState.Connected;
                    _receiveTask = Task.Run(() => ReceiveLoopAsync(socket, loopCts.Token));
                    _sendTask = Task.Run(() => SendLoopAsync(socket, loopCts.Token));
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _state = (int)ClientConnectionState.Error;
                socket.Dispose();
                loopCts.Dispose();
                throw;
            }
        }

        public Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        {
            if (payload.IsEmpty || !IsOpen)
            {
                return Task.CompletedTask;
            }

            byte[] copy = payload.ToArray();
            EnqueueSend(copy);
            return Task.CompletedTask;
        }

        public void EnqueueSend(byte[] payload)
        {
            if (payload == null || payload.Length == 0 || !IsOpen)
            {
                return;
            }

            // Bounded outbound queue: drop oldest frame if congested so Unity main thread never blocks.
            while (_outboundQueue.Count >= MaxOutboundQueueDepth)
            {
                _outboundQueue.TryDequeue(out _);
            }

            _outboundQueue.Enqueue(payload);
            try
            {
                _sendSignal.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public bool TryDequeueReceived(out byte[] payload)
        {
            return _inboundQueue.TryDequeue(out payload);
        }

        public async Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            ClientWebSocket socketToClose;
            CancellationTokenSource ctsToCancel;
            Task recvTask;
            Task sndTask;

            lock (_lifecycleLock)
            {
                socketToClose = _socket;
                ctsToCancel = _loopCts;
                recvTask = _receiveTask;
                sndTask = _sendTask;

                _socket = null;
                _loopCts = null;
                _receiveTask = null;
                _sendTask = null;
            }

            if (ctsToCancel != null)
            {
                try { ctsToCancel.Cancel(); } catch { }
            }

            if (socketToClose != null)
            {
                try
                {
                    if (socketToClose.State == WebSocketState.Open || socketToClose.State == WebSocketState.CloseReceived)
                    {
                        using (CancellationTokenSource closeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        {
                            closeCts.CancelAfter(TimeSpan.FromMilliseconds(500));
                            await socketToClose.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", closeCts.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch
                {
                    try { socketToClose.Abort(); } catch { }
                }
                finally
                {
                    socketToClose.Dispose();
                }
            }

            if (recvTask != null)
            {
                try { await Task.WhenAny(recvTask, Task.Delay(300)).ConfigureAwait(false); } catch { }
            }

            if (sndTask != null)
            {
                try { await Task.WhenAny(sndTask, Task.Delay(300)).ConfigureAwait(false); } catch { }
            }

            if (ctsToCancel != null)
            {
                ctsToCancel.Dispose();
            }

            DrainQueues();

            if (_state != (int)ClientConnectionState.Error)
            {
                _state = (int)ClientConnectionState.Disconnected;
            }
        }

        public void Close()
        {
            ClientWebSocket socketToClose;
            CancellationTokenSource ctsToCancel;

            lock (_lifecycleLock)
            {
                socketToClose = _socket;
                ctsToCancel = _loopCts;
                _socket = null;
                _loopCts = null;
                _receiveTask = null;
                _sendTask = null;
            }

            if (ctsToCancel != null)
            {
                try { ctsToCancel.Cancel(); } catch { }
                try { ctsToCancel.Dispose(); } catch { }
            }

            if (socketToClose != null)
            {
                try { socketToClose.Abort(); } catch { }
                try { socketToClose.Dispose(); } catch { }
            }

            DrainQueues();
            _state = (int)ClientConnectionState.Disconnected;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
            _sendSignal.Dispose();
        }

        private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
        {
            byte[] buffer = new byte[8192];
            using (MemoryStream ms = new MemoryStream(8192))
            {
                try
                {
                    while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                    {
                        ms.SetLength(0);
                        WebSocketReceiveResult result;

                        do
                        {
                            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);

                            if (result.MessageType == WebSocketMessageType.Close)
                            {
                                _state = (int)ClientConnectionState.Disconnected;
                                return;
                            }

                            if (result.Count > 0)
                            {
                                if (ms.Length + result.Count > MaxInboundMessageBytes)
                                {
                                    LastError = "Inbound WebSocket frame exceeded maximum size.";
                                    _state = (int)ClientConnectionState.Error;
                                    return;
                                }

                                ms.Write(buffer, 0, result.Count);
                            }
                        }
                        while (!result.EndOfMessage);

                        if (result.MessageType == WebSocketMessageType.Binary && ms.Length > 0)
                        {
                            byte[] frame = ms.ToArray();
                            Interlocked.Add(ref _bytesReceived, frame.Length);
                            _inboundQueue.Enqueue(frame);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        LastError = ex.Message;
                        _state = (int)ClientConnectionState.Error;
                    }
                }
                finally
                {
                    if (_state == (int)ClientConnectionState.Connected)
                    {
                        _state = (int)ClientConnectionState.Disconnected;
                    }
                }
            }
        }

        private async Task SendLoopAsync(ClientWebSocket socket, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    await _sendSignal.WaitAsync(ct).ConfigureAwait(false);

                    while (_outboundQueue.TryDequeue(out byte[] payload))
                    {
                        if (ct.IsCancellationRequested || socket.State != WebSocketState.Open)
                        {
                            return;
                        }

                        await socket.SendAsync(
                            new ArraySegment<byte>(payload),
                            WebSocketMessageType.Binary,
                            true,
                            ct).ConfigureAwait(false);

                        Interlocked.Add(ref _bytesSent, payload.Length);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    LastError = ex.Message;
                    _state = (int)ClientConnectionState.Error;
                }
            }
        }

        private void DrainQueues()
        {
            while (_inboundQueue.TryDequeue(out _)) { }
            while (_outboundQueue.TryDequeue(out _)) { }
        }
#endif
    }
}
