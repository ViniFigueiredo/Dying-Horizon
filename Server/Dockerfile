# =============================================================================
# Dying Horizon — Authoritative Dedicated Server (.NET 8 Multi-Stage Container)
# =============================================================================
# IMPORTANT: Build from the REPOSITORY ROOT so `DyingHorizon.Shared.csproj`
# can compile `Packages/com.dyinghorizon.shared/Runtime/**/*.cs`:
#
#   docker build -f Server/Dockerfile -t dying-horizon-server .
#   docker run --rm -p 8080:8080 dying-horizon-server
# =============================================================================

# -----------------------------------------------------------------------------
# Stage 1: Restore & Publish (.NET 8 SDK)
# -----------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project manifests first to maximize Docker layer cache hits on restore
COPY Server/DyingHorizon.Shared/DyingHorizon.Shared.csproj Server/DyingHorizon.Shared/
COPY Server/DyingHorizon.Server/DyingHorizon.Server.csproj Server/DyingHorizon.Server/

RUN dotnet restore Server/DyingHorizon.Server/DyingHorizon.Server.csproj

# Copy shared pure-C# ECS package and server sources
COPY Packages/com.dyinghorizon.shared/ Packages/com.dyinghorizon.shared/
COPY Server/DyingHorizon.Shared/ Server/DyingHorizon.Shared/
COPY Server/DyingHorizon.Server/ Server/DyingHorizon.Server/

RUN dotnet publish Server/DyingHorizon.Server/DyingHorizon.Server.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

# -----------------------------------------------------------------------------
# Stage 2: Minimal Non-Root Runtime (.NET 8 ASP.NET Core)
# -----------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Install curl for container liveness HEALTHCHECK against /healthz
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

# Copy published binaries owned by the built-in non-root `app` user (UID 1654)
COPY --from=build --chown=app:app /app/publish .
# Explicitly copy staged static PWA assets (always succeeds via wwwroot/.gitkeep)
COPY --from=build --chown=app:app /src/Server/DyingHorizon.Server/wwwroot /app/wwwroot

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=1 \
    PORT=8080 \
    DH_PORT=8080 \
    DH_WORLD_SEED=2026 \
    DH_CHUNKS_X=16 \
    DH_CHUNKS_Y=16 \
    DH_MAX_PLAYERS=100 \
    DH_TICK_RATE=20 \
    DH_AOI_RADIUS=28 \
    DH_PVP_ENABLED=false \
    DH_PWA_ROOT=wwwroot \
    DH_ALLOWED_ORIGINS=*

EXPOSE 8080

USER app

HEALTHCHECK --interval=15s --timeout=3s --start-period=10s --retries=3 \
    CMD curl -fsS "http://127.0.0.1:${PORT:-8080}/healthz" >/dev/null || exit 1

ENTRYPOINT ["dotnet", "DyingHorizon.Server.dll"]
