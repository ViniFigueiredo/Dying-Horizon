using System;
using System.Threading;
using System.Threading.Tasks;

namespace DyingHorizon.Shared.Protocol
{
    public interface IConnection
    {
        bool IsOpen { get; }
        Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default);
        bool TryDequeueReceived(out byte[] payload);
        void Close();
    }

    public interface INetworkClientTransport : IConnection
    {
        Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default);
        Task DisconnectAsync(CancellationToken cancellationToken = default);
    }
}
