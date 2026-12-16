using System.Globalization;
using DyingHorizon.Shared.World;

namespace DyingHorizon.Server.Config;

public sealed class ServerOptions
{
    public const int DefaultPort = 8080;
    public const int DefaultMaxPlayers = 100;
    public const int DefaultTickRateHz = 20;
    public const float DefaultAoiRadius = 28.0f;
    public const float DefaultAoiHysteresis = 4.0f;
    public const float DefaultCombatEventRadius = 32.0f;
    public const string DefaultPwaRootPath = "wwwroot";
    public const string DefaultAllowedOrigins = "*";

    public int Port { get; set; } = DefaultPort;
    public int WorldSeed { get; set; } = WorldConfig.DefaultSeed;
    public int ChunksX { get; set; } = WorldConfig.DefaultChunksX;
    public int ChunksY { get; set; } = WorldConfig.DefaultChunksY;
    public int MaxPlayers { get; set; } = DefaultMaxPlayers;
    public int TickRateHz { get; set; } = DefaultTickRateHz;
    public float AoiRadius { get; set; } = DefaultAoiRadius;
    public float AoiExitHysteresis { get; set; } = DefaultAoiHysteresis;
    public float CombatEventRadius { get; set; } = DefaultCombatEventRadius;
    public bool PvpEnabled { get; set; } = false;
    public int MaxMutantEntities { get; set; } = 260;
    public int MaxLootEntities { get; set; } = 900;
    public string Version { get; set; } = "1.0.0";
    public string PwaRootPath { get; set; } = DefaultPwaRootPath;
    public string AllowedOrigins { get; set; } = DefaultAllowedOrigins;

    public float AoiExitRadius => AoiRadius + AoiExitHysteresis;

    public WorldConfig ToWorldConfig() =>
        new WorldConfig(WorldSeed, ChunksX, ChunksY, WorldConfig.FixedChunkSize);

    public static ServerOptions FromConfiguration(IConfiguration configuration)
    {
        var options = new ServerOptions();
        configuration.GetSection("Server").Bind(options);

        // Port precedence: explicit non-default PORT (Cloud Run), then DH_PORT, then PORT, then appsettings.json.
        bool hasPort = TryGetEnvInt("PORT", out int envPort);
        bool hasDhPort = TryGetEnvInt("DH_PORT", out int envDhPort);

        if (hasPort && envPort != DefaultPort)
        {
            options.Port = envPort;
        }
        else if (hasDhPort)
        {
            options.Port = envDhPort;
        }
        else if (hasPort)
        {
            options.Port = envPort;
        }

        if (TryGetEnvInt("DH_WORLD_SEED", out int seed)) options.WorldSeed = seed;
        if (TryGetEnvInt("DH_CHUNKS_X", out int cx)) options.ChunksX = cx;
        if (TryGetEnvInt("DH_CHUNKS_Y", out int cy)) options.ChunksY = cy;
        if (TryGetEnvInt("DH_MAX_PLAYERS", out int maxPlayers)) options.MaxPlayers = maxPlayers;
        if (TryGetEnvInt("DH_TICK_RATE", out int tickRate)) options.TickRateHz = tickRate;
        if (TryGetEnvFloat("DH_AOI_RADIUS", out float aoiRadius)) options.AoiRadius = aoiRadius;
        if (TryGetEnvBool("DH_PVP_ENABLED", out bool pvp)) options.PvpEnabled = pvp;
        if (TryGetEnvInt("DH_MAX_MUTANTS", out int maxMutants)) options.MaxMutantEntities = maxMutants;
        if (TryGetEnvInt("DH_MAX_LOOT", out int maxLoot)) options.MaxLootEntities = maxLoot;
        if (TryGetEnvString("DH_PWA_ROOT", out string pwaRoot)) options.PwaRootPath = pwaRoot;
        if (TryGetEnvString("DH_ALLOWED_ORIGINS", out string allowedOrigins)) options.AllowedOrigins = allowedOrigins;

        options.ValidateAndClamp();
        return options;
    }

    public void ValidateAndClamp()
    {
        if (Port < 0 || Port > 65535) Port = DefaultPort;
        ChunksX = Math.Clamp(ChunksX, WorldConfig.MinChunks, WorldConfig.MaxChunks);
        ChunksY = Math.Clamp(ChunksY, WorldConfig.MinChunks, WorldConfig.MaxChunks);
        MaxPlayers = Math.Clamp(MaxPlayers, 1, 1000);
        TickRateHz = Math.Clamp(TickRateHz, 5, 60);
        AoiRadius = Math.Clamp(AoiRadius, 8.0f, 128.0f);
        AoiExitHysteresis = Math.Clamp(AoiExitHysteresis, 1.0f, 32.0f);
        CombatEventRadius = Math.Clamp(CombatEventRadius, AoiRadius, 160.0f);
        MaxMutantEntities = Math.Clamp(MaxMutantEntities, 0, 5000);
        MaxLootEntities = Math.Clamp(MaxLootEntities, 0, 5000);
        if (string.IsNullOrWhiteSpace(Version)) Version = "1.0.0";
        if (string.IsNullOrWhiteSpace(PwaRootPath)) PwaRootPath = DefaultPwaRootPath;
        if (string.IsNullOrWhiteSpace(AllowedOrigins)) AllowedOrigins = DefaultAllowedOrigins;
    }

    private static bool TryGetEnvString(string key, out string value)
    {
        string? raw = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = string.Empty;
            return false;
        }

        value = raw.Trim();
        return true;
    }

    private static bool TryGetEnvInt(string key, out int value)
    {
        string? raw = Environment.GetEnvironmentVariable(key);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetEnvFloat(string key, out float value)
    {
        string? raw = Environment.GetEnvironmentVariable(key);
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && float.IsFinite(value);
    }

    private static bool TryGetEnvBool(string key, out bool value)
    {
        string? raw = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = false;
            return false;
        }

        if (bool.TryParse(raw, out value))
        {
            return true;
        }

        if (raw == "1") { value = true; return true; }
        if (raw == "0") { value = false; return true; }
        return false;
    }
}
