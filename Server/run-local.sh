#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
PROJECT_PATH="${SCRIPT_DIR}/DyingHorizon.Server/DyingHorizon.Server.csproj"

resolve_dotnet() {
  if [[ -x "${HOME}/.dotnet/dotnet" ]]; then
    echo "${HOME}/.dotnet/dotnet"
    return 0
  fi
  if command -v dotnet >/dev/null 2>&1; then
    command -v dotnet
    return 0
  fi
  echo "Error: Could not locate .NET 8 SDK ('dotnet'). Install .NET 8 SDK or add ~/.dotnet to PATH." >&2
  return 1
}

DOTNET_BIN="$(resolve_dotnet)"

export PORT="${PORT:-${DH_PORT:-8080}}"
export DH_PORT="${DH_PORT:-${PORT}}"
export DH_WORLD_SEED="${DH_WORLD_SEED:-2026}"
export DH_CHUNKS_X="${DH_CHUNKS_X:-16}"
export DH_CHUNKS_Y="${DH_CHUNKS_Y:-16}"
export DH_MAX_PLAYERS="${DH_MAX_PLAYERS:-100}"
export DH_TICK_RATE="${DH_TICK_RATE:-20}"
export DH_AOI_RADIUS="${DH_AOI_RADIUS:-28}"
export DH_PVP_ENABLED="${DH_PVP_ENABLED:-false}"
CONFIGURATION="${CONFIGURATION:-Release}"

echo "=============================================================="
echo "  Dying Horizon - Authoritative Dedicated Server (.NET 8)"
echo "=============================================================="
echo "  dotnet       : ${DOTNET_BIN}"
echo "  WebSocket    : ws://127.0.0.1:${PORT}/ws"
echo "  Status JSON  : http://127.0.0.1:${PORT}/status"
echo "  Healthz      : http://127.0.0.1:${PORT}/healthz"
echo "  Metrics      : http://127.0.0.1:${PORT}/metrics"
echo "  World Config : seed=${DH_WORLD_SEED}, chunks=${DH_CHUNKS_X}x${DH_CHUNKS_Y}, tick=${DH_TICK_RATE}Hz, maxPlayers=${DH_MAX_PLAYERS}, AOI=${DH_AOI_RADIUS}"
echo "=============================================================="

cd "${REPO_ROOT}"
exec "${DOTNET_BIN}" run --configuration "${CONFIGURATION}" --project "${PROJECT_PATH}"
