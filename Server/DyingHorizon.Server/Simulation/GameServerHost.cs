using System.Diagnostics;
using DyingHorizon.Server.Config;
using DyingHorizon.Server.Observability;

namespace DyingHorizon.Server.Simulation;

// Fixed-rate simulation loop with a catch-up tick cap.
public sealed class GameServerHost : BackgroundService
{
    public const int MaxCatchUpTicks = 3;

    private readonly ServerWorldRunner _runner;
    private readonly ServerOptions _options;
    private readonly ServerMetrics _metrics;
    private readonly ILogger<GameServerHost> _logger;

    public GameServerHost(
        ServerWorldRunner runner,
        ServerOptions options,
        ServerMetrics metrics,
        ILogger<GameServerHost> logger)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsReady => _runner.IsReady;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _runner.InitializeWorld();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _runner.InitializeWorld();

        double tickDurationSec = 1.0 / _options.TickRateHz;
        long tickDurationSw = (long)Math.Round(tickDurationSec * Stopwatch.Frequency);
        long maxAccumulatorSw = tickDurationSw * MaxCatchUpTicks;

        _logger.LogInformation(
            "GameServerHost simulation loop started at {TickRateHz} Hz (dt={DtMs:F1} ms, maxCatchUp={MaxCatchUp}).",
            _options.TickRateHz,
            tickDurationSec * 1000.0,
            MaxCatchUpTicks);

        long prevTimestamp = Stopwatch.GetTimestamp();
        long accumulatorSw = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            long now = Stopwatch.GetTimestamp();
            long elapsedSw = now - prevTimestamp;
            prevTimestamp = now;

            if (elapsedSw > 0)
            {
                accumulatorSw += elapsedSw;
                if (accumulatorSw > maxAccumulatorSw)
                {
                    accumulatorSw = maxAccumulatorSw;
                }
            }

            int ticksExecuted = 0;
            while (accumulatorSw >= tickDurationSw && ticksExecuted < MaxCatchUpTicks)
            {
                long tickStart = Stopwatch.GetTimestamp();
                try
                {
                    _runner.StepTick();
                }
                catch (Exception ex)
                {
                    _metrics.IncrementUnhandledExceptions();
                    _logger.LogError(ex, "Unhandled exception during simulation tick {Tick}.", _runner.CurrentTick);
                }

                double tickElapsedMs = (Stopwatch.GetTimestamp() - tickStart) * 1000.0 / Stopwatch.Frequency;
                _metrics.RecordTickDurationMs(tickElapsedMs);
                _metrics.IncrementTicks();

                accumulatorSw -= tickDurationSw;
                ticksExecuted++;
            }

            long remainingSw = tickDurationSw - accumulatorSw;
            if (remainingSw > 0)
            {
                double remainingMs = remainingSw * 1000.0 / Stopwatch.Frequency;
                int sleepMs = (int)Math.Floor(remainingMs);
                try
                {
                    if (sleepMs >= 2)
                    {
                        await Task.Delay(Math.Min(sleepMs, 15), stoppingToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Yield();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("GameServerHost simulation loop stopped cleanly at tick {Tick}.", _runner.CurrentTick);
    }
}
