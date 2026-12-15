using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DyingHorizon.Server.Observability;

public readonly record struct TickDurationSnapshot(
    double P50Ms,
    double P95Ms,
    double MaxMs,
    double AvgMs,
    int SampleCount);

public sealed class ServerMetrics
{
    public const int RollingWindowSize = 200;

    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly double[] _tickWindow = new double[RollingWindowSize];
    private readonly object _windowLock = new();
    private int _windowWriteIndex;
    private int _windowCount;

    private long _bytesSentTotal;
    private long _bytesReceivedTotal;
    private long _packetsReceivedTotal;
    private long _packetsSentTotal;
    private long _totalConnectionsAccepted;
    private long _totalConnectionsRejected;
    private long _totalTicks;
    private long _unhandledExceptions;
    private long _droppedInboundPackets;
    private long _droppedOutboundPackets;
    private long _rateLimitedPackets;

    public long BytesSentTotal => Interlocked.Read(ref _bytesSentTotal);
    public long BytesReceivedTotal => Interlocked.Read(ref _bytesReceivedTotal);
    public long PacketsReceivedTotal => Interlocked.Read(ref _packetsReceivedTotal);
    public long PacketsSentTotal => Interlocked.Read(ref _packetsSentTotal);
    public long TotalConnectionsAccepted => Interlocked.Read(ref _totalConnectionsAccepted);
    public long TotalConnectionsRejected => Interlocked.Read(ref _totalConnectionsRejected);
    public long TotalTicks => Interlocked.Read(ref _totalTicks);
    public long UnhandledExceptions => Interlocked.Read(ref _unhandledExceptions);
    public long DroppedInboundPackets => Interlocked.Read(ref _droppedInboundPackets);
    public long DroppedOutboundPackets => Interlocked.Read(ref _droppedOutboundPackets);
    public long RateLimitedPackets => Interlocked.Read(ref _rateLimitedPackets);

    public double UptimeSeconds =>
        (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency;

    public void RecordBytesSent(int bytes)
    {
        if (bytes > 0) Interlocked.Add(ref _bytesSentTotal, bytes);
    }

    public void RecordBytesReceived(int bytes)
    {
        if (bytes > 0) Interlocked.Add(ref _bytesReceivedTotal, bytes);
    }

    public void RecordPacketSent() => Interlocked.Increment(ref _packetsSentTotal);
    public void RecordPacketReceived() => Interlocked.Increment(ref _packetsReceivedTotal);
    public void RecordConnectionAccepted() => Interlocked.Increment(ref _totalConnectionsAccepted);
    public void RecordConnectionRejected() => Interlocked.Increment(ref _totalConnectionsRejected);
    public void IncrementTicks() => Interlocked.Increment(ref _totalTicks);
    public void IncrementUnhandledExceptions() => Interlocked.Increment(ref _unhandledExceptions);
    public void RecordDroppedInbound() => Interlocked.Increment(ref _droppedInboundPackets);
    public void RecordDroppedOutbound() => Interlocked.Increment(ref _droppedOutboundPackets);
    public void RecordRateLimited() => Interlocked.Increment(ref _rateLimitedPackets);

    public void RecordTickDurationMs(double durationMs)
    {
        if (durationMs < 0.0 || double.IsNaN(durationMs) || double.IsInfinity(durationMs))
        {
            return;
        }

        lock (_windowLock)
        {
            _tickWindow[_windowWriteIndex] = durationMs;
            _windowWriteIndex = (_windowWriteIndex + 1) % RollingWindowSize;
            if (_windowCount < RollingWindowSize)
            {
                _windowCount++;
            }
        }
    }

    public TickDurationSnapshot GetTickDurationStats()
    {
        double[] copy;
        int count;
        lock (_windowLock)
        {
            count = _windowCount;
            if (count == 0)
            {
                return new TickDurationSnapshot(0, 0, 0, 0, 0);
            }

            copy = new double[count];
            Array.Copy(_tickWindow, 0, copy, 0, count);
        }

        Array.Sort(copy);

        double sum = 0.0;
        for (int i = 0; i < count; i++)
        {
            sum += copy[i];
        }

        double p50 = Percentile(copy, 0.50);
        double p95 = Percentile(copy, 0.95);
        double max = copy[count - 1];
        double avg = sum / count;

        return new TickDurationSnapshot(p50, p95, max, avg, count);
    }

    public string FormatPrometheus(int activePlayers, int totalEntities, int loadedChunks)
    {
        TickDurationSnapshot ticks = GetTickDurationStats();
        CultureInfo inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(1024);

        sb.AppendLine("# HELP dh_active_players Current number of connected players.");
        sb.AppendLine("# TYPE dh_active_players gauge");
        sb.Append("dh_active_players ").AppendLine(activePlayers.ToString(inv));

        sb.AppendLine("# HELP dh_total_entities Current total alive ECS entities.");
        sb.AppendLine("# TYPE dh_total_entities gauge");
        sb.Append("dh_total_entities ").AppendLine(totalEntities.ToString(inv));

        sb.AppendLine("# HELP dh_loaded_chunks Number of preloaded world chunks.");
        sb.AppendLine("# TYPE dh_loaded_chunks gauge");
        sb.Append("dh_loaded_chunks ").AppendLine(loadedChunks.ToString(inv));

        sb.AppendLine("# HELP dh_tick_duration_ms_p50 Rolling 50th percentile simulation tick duration in ms.");
        sb.AppendLine("# TYPE dh_tick_duration_ms_p50 gauge");
        sb.Append("dh_tick_duration_ms_p50 ").AppendLine(ticks.P50Ms.ToString("F3", inv));

        sb.AppendLine("# HELP dh_tick_duration_ms_p95 Rolling 95th percentile simulation tick duration in ms.");
        sb.AppendLine("# TYPE dh_tick_duration_ms_p95 gauge");
        sb.Append("dh_tick_duration_ms_p95 ").AppendLine(ticks.P95Ms.ToString("F3", inv));

        sb.AppendLine("# HELP dh_tick_duration_ms_max Rolling maximum simulation tick duration in ms.");
        sb.AppendLine("# TYPE dh_tick_duration_ms_max gauge");
        sb.Append("dh_tick_duration_ms_max ").AppendLine(ticks.MaxMs.ToString("F3", inv));

        sb.AppendLine("# HELP dh_ticks_total Total simulation ticks executed.");
        sb.AppendLine("# TYPE dh_ticks_total counter");
        sb.Append("dh_ticks_total ").AppendLine(TotalTicks.ToString(inv));

        sb.AppendLine("# HELP dh_bytes_sent_total Total outbound binary payload bytes sent.");
        sb.AppendLine("# TYPE dh_bytes_sent_total counter");
        sb.Append("dh_bytes_sent_total ").AppendLine(BytesSentTotal.ToString(inv));

        sb.AppendLine("# HELP dh_bytes_received_total Total inbound binary payload bytes received.");
        sb.AppendLine("# TYPE dh_bytes_received_total counter");
        sb.Append("dh_bytes_received_total ").AppendLine(BytesReceivedTotal.ToString(inv));

        sb.AppendLine("# HELP dh_packets_sent_total Total outbound binary packets sent.");
        sb.AppendLine("# TYPE dh_packets_sent_total counter");
        sb.Append("dh_packets_sent_total ").AppendLine(PacketsSentTotal.ToString(inv));

        sb.AppendLine("# HELP dh_packets_received_total Total inbound binary packets received.");
        sb.AppendLine("# TYPE dh_packets_received_total counter");
        sb.Append("dh_packets_received_total ").AppendLine(PacketsReceivedTotal.ToString(inv));

        sb.AppendLine("# HELP dh_connections_accepted_total Total WebSocket connections accepted.");
        sb.AppendLine("# TYPE dh_connections_accepted_total counter");
        sb.Append("dh_connections_accepted_total ").AppendLine(TotalConnectionsAccepted.ToString(inv));

        sb.AppendLine("# HELP dh_dropped_outbound_packets_total Total outbound packets dropped due to slow clients.");
        sb.AppendLine("# TYPE dh_dropped_outbound_packets_total counter");
        sb.Append("dh_dropped_outbound_packets_total ").AppendLine(DroppedOutboundPackets.ToString(inv));

        sb.AppendLine("# HELP dh_unhandled_exceptions_total Total unhandled simulation loop exceptions.");
        sb.AppendLine("# TYPE dh_unhandled_exceptions_total counter");
        sb.Append("dh_unhandled_exceptions_total ").AppendLine(UnhandledExceptions.ToString(inv));

        sb.AppendLine("# HELP dh_uptime_seconds Server uptime in seconds.");
        sb.AppendLine("# TYPE dh_uptime_seconds gauge");
        sb.Append("dh_uptime_seconds ").AppendLine(UptimeSeconds.ToString("F2", inv));

        return sb.ToString();
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        if (sorted.Length == 1) return sorted[0];

        double idx = (sorted.Length - 1) * p;
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        double frac = idx - lo;
        return sorted[lo] + ((sorted[hi] - sorted[lo]) * frac);
    }
}
