using System.Net.WebSockets;
using DyingHorizon.Server.Config;
using DyingHorizon.Server.Network;
using DyingHorizon.Server.Observability;
using DyingHorizon.Server.Simulation;

namespace DyingHorizon.Server;

public partial class Program
{
    public static async Task Main(string[] args)
    {
        WebApplication app = BuildApplication(args);
        await app.RunAsync();
    }

    public static WebApplication BuildApplication(
        string[]? args = null,
        Action<ServerOptions>? configureOptions = null,
        string? listenUrlOverride = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args ?? Array.Empty<string>());

        ServerOptions options = ServerOptions.FromConfiguration(builder.Configuration);
        configureOptions?.Invoke(options);
        options.ValidateAndClamp();

        if (!string.IsNullOrWhiteSpace(listenUrlOverride))
        {
            builder.WebHost.UseUrls(listenUrlOverride);
        }
        else
        {
            builder.WebHost.UseUrls($"http://0.0.0.0:{options.Port}");
        }

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<ServerMetrics>();
        builder.Services.AddSingleton<InterestManager>();
        builder.Services.AddSingleton<ServerWorldRunner>();
        builder.Services.AddSingleton<GameServerHost>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<GameServerHost>());

        WebApplication app = builder.Build();

        app.UseRouting();

        app.Use(async (context, next) =>
        {
            ApplyCorsHeaders(context, options);
            if (HttpMethods.IsOptions(context.Request.Method)
                && context.Request.Headers.ContainsKey("Access-Control-Request-Method"))
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            await next();
        });

        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(20)
        });

        MapEndpoints(app);

        // Static PWA files must run after API and WebSocket endpoint routing.
        app.UseMiddleware<PwaStaticFileMiddleware>();
        return app;
    }

    private static void ApplyCorsHeaders(HttpContext context, ServerOptions options)
    {
        string allowed = options.AllowedOrigins;
        if (string.IsNullOrWhiteSpace(allowed))
        {
            return;
        }

        string? origin = context.Request.Headers["Origin"].FirstOrDefault();
        if (string.IsNullOrEmpty(origin))
        {
            return;
        }

        if (allowed == "*")
        {
            context.Response.Headers["Access-Control-Allow-Origin"] = "*";
            context.Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
            context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, If-None-Match, Accept-Encoding";
            return;
        }

        string[] configuredOrigins = allowed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string configuredOrigin in configuredOrigins)
        {
            if (string.Equals(configuredOrigin, origin, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers["Access-Control-Allow-Origin"] = origin;
                context.Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
                context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, If-None-Match, Accept-Encoding";
                context.Response.Headers.AppendCommaSeparatedValues("Vary", "Origin");
                return;
            }
        }
    }

    private static void MapEndpoints(WebApplication app)
    {
        app.MapGet("/healthz", (ServerWorldRunner runner) =>
        {
            return Results.Ok(new
            {
                status = "ok",
                tick = runner.CurrentTick
            });
        });

        app.MapGet("/readyz", (ServerWorldRunner runner) =>
        {
            if (!runner.IsReady)
            {
                return Results.Json(new { status = "initializing" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok(new
            {
                status = "ready",
                loadedChunks = runner.LoadedChunkCount,
                totalEntities = runner.TotalEntityCount
            });
        });

        app.MapGet("/status", (ServerWorldRunner runner, ServerOptions options, ServerMetrics metrics) =>
        {
            TickDurationSnapshot tickStats = metrics.GetTickDurationStats();
            return Results.Ok(new
            {
                seed = options.WorldSeed,
                chunksX = options.ChunksX,
                chunksY = options.ChunksY,
                chunkSize = runner.WorldConfig.ChunkSize,
                tickRateHz = options.TickRateHz,
                aoiRadius = options.AoiRadius,
                pvpEnabled = options.PvpEnabled,
                activePlayers = runner.ActivePlayerCount,
                connectedSessions = runner.ConnectedSessionCount,
                maxPlayers = options.MaxPlayers,
                totalEntities = runner.TotalEntityCount,
                loadedChunks = runner.LoadedChunkCount,
                currentTick = runner.CurrentTick,
                worldTimeOfDay = Math.Round(runner.WorldTimeOfDay, 4),
                tickP50Ms = Math.Round(tickStats.P50Ms, 3),
                tickP95Ms = Math.Round(tickStats.P95Ms, 3),
                tickMaxMs = Math.Round(tickStats.MaxMs, 3),
                uptimeSeconds = Math.Round(metrics.UptimeSeconds, 2),
                version = options.Version
            });
        });

        app.MapGet("/metrics", (ServerWorldRunner runner, ServerMetrics metrics) =>
        {
            string body = metrics.FormatPrometheus(
                runner.ActivePlayerCount,
                runner.TotalEntityCount,
                runner.LoadedChunkCount);
            return Results.Text(body, "text/plain; version=0.0.4; charset=utf-8");
        });

        app.Map("/ws", async (
            HttpContext context,
            ServerWorldRunner runner,
            ServerOptions options,
            ServerMetrics metrics,
            IHostApplicationLifetime lifetime,
            ILogger<WebSocketConnection> wsLogger) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket upgrade required.");
                return;
            }

            if (!runner.IsReady)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsync("Server world is initializing.");
                return;
            }

            // Reject before WebSocket upgrade when already at capacity.
            if (runner.ConnectedSessionCount >= options.MaxPlayers)
            {
                metrics.RecordConnectionRejected();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "server_full",
                    maxPlayers = options.MaxPlayers
                });
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            using var connection = new WebSocketConnection(socket, metrics, wsLogger);

            if (!runner.TryAcceptConnection(connection, out ClientSession? session) || session == null)
            {
                try
                {
                    await socket.CloseAsync(
                        WebSocketCloseStatus.PolicyViolation,
                        "Server is full",
                        CancellationToken.None);
                }
                catch
                {
                    // Ignore close error on rejected socket.
                }

                return;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted,
                lifetime.ApplicationStopping);

            try
            {
                await connection.RunAsync(linkedCts.Token);
            }
            finally
            {
                runner.NotifyDisconnected(session.SessionId);
            }
        });
    }
}
