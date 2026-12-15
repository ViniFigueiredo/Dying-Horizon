#!/usr/bin/env bash
# Dying Horizon â€” One-Command GCP Cloud Run Deployment Script (Bash)
# Usage:
#   ./Deploy/gcp/deploy-cloudrun.sh --project <YOUR_GCP_PROJECT>
#   ./Deploy/gcp/deploy-cloudrun.sh --project my-proj --region southamerica-east1 --max-players 100

set -euo pipefail

PROJECT_ID="${PROJECT_ID:-}"
REGION="${REGION:-us-central1}"
SERVICE_NAME="${SERVICE_NAME:-dying-horizon-server}"
REPO_NAME="${REPO_NAME:-dying-horizon}"
WORLD_SEED="${DH_WORLD_SEED:-2026}"
CHUNKS_X="${DH_CHUNKS_X:-16}"
CHUNKS_Y="${DH_CHUNKS_Y:-16}"
MAX_PLAYERS="${DH_MAX_PLAYERS:-100}"
TICK_RATE="${DH_TICK_RATE:-20}"
AOI_RADIUS="${DH_AOI_RADIUS:-28}"
PVP_ENABLED="${DH_PVP_ENABLED:-false}"
SKIP_API_ENABLE=false

usage() {
  cat <<'EOF'
Usage: deploy-cloudrun.sh [OPTIONS]

Options:
  --project ID         GCP Project ID (defaults to active gcloud config project)
  --region REGION      GCP region (default: us-central1)
  --service NAME       Cloud Run service name (default: dying-horizon-server)
  --repo NAME          Artifact Registry Docker repo name (default: dying-horizon)
  --seed INT           Deterministic world seed (default: 2026)
  --chunks-x INT       World width in chunks, 4..32 (default: 16)
  --chunks-y INT       World height in chunks, 4..32 (default: 16)
  --max-players INT    Max simultaneous players (default: 100)
  --tick-rate INT      Simulation tick rate in Hz (default: 20)
  --aoi-radius INT     Spatial AOI enter radius in tiles (default: 28)
  --pvp BOOL           Enable PvP friendly fire: true|false (default: false)
  --skip-api-enable    Skip 'gcloud services enable' step
  -h, --help           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --project) PROJECT_ID="$2"; shift 2 ;;
    --region) REGION="$2"; shift 2 ;;
    --service) SERVICE_NAME="$2"; shift 2 ;;
    --repo) REPO_NAME="$2"; shift 2 ;;
    --seed) WORLD_SEED="$2"; shift 2 ;;
    --chunks-x) CHUNKS_X="$2"; shift 2 ;;
    --chunks-y) CHUNKS_Y="$2"; shift 2 ;;
    --max-players) MAX_PLAYERS="$2"; shift 2 ;;
    --tick-rate) TICK_RATE="$2"; shift 2 ;;
    --aoi-radius) AOI_RADIUS="$2"; shift 2 ;;
    --pvp) PVP_ENABLED="$2"; shift 2 ;;
    --skip-api-enable) SKIP_API_ENABLE=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Error: unknown argument '$1'" >&2; usage; exit 1 ;;
  esac
done

# Validate numeric bounds
if (( CHUNKS_X < 4 || CHUNKS_X > 32 || CHUNKS_Y < 4 || CHUNKS_Y > 32 )); then
  echo "Error: --chunks-x and --chunks-y must be between 4 and 32." >&2
  exit 1
fi
if (( MAX_PLAYERS < 1 || MAX_PLAYERS > 500 )); then
  echo "Error: --max-players must be between 1 and 500." >&2
  exit 1
fi
if [[ "$PVP_ENABLED" != "true" && "$PVP_ENABLED" != "false" ]]; then
  echo "Error: --pvp must be 'true' or 'false'." >&2
  exit 1
fi

# 1. Resolve repository root
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

if [[ ! -f "${REPO_ROOT}/Server/Dockerfile" ]]; then
  echo "Error: Server/Dockerfile not found under ${REPO_ROOT}" >&2
  exit 1
fi
if [[ ! -f "${REPO_ROOT}/Deploy/gcp/cloudbuild.yaml" ]]; then
  echo "Error: Deploy/gcp/cloudbuild.yaml not found under ${REPO_ROOT}" >&2
  exit 1
fi

# 2. Verify gcloud CLI and active auth
if ! command -v gcloud >/dev/null 2>&1; then
  echo "Error: Google Cloud CLI ('gcloud') is not installed or not on PATH." >&2
  echo "Install from: https://cloud.google.com/sdk/docs/install" >&2
  exit 1
fi

ACTIVE_ACCOUNT="$(gcloud auth list --filter='status:ACTIVE' --format='value(account)' 2>/dev/null | head -n 1 || true)"
if [[ -z "${ACTIVE_ACCOUNT}" ]]; then
  echo "Error: No active gcloud account found. Run 'gcloud auth login' first." >&2
  exit 1
fi

if [[ -z "${PROJECT_ID}" ]]; then
  PROJECT_ID="$(gcloud config get-value project 2>/dev/null || true)"
  [[ "${PROJECT_ID}" == "(unset)" ]] && PROJECT_ID=""
fi
if [[ -z "${PROJECT_ID}" ]]; then
  echo "Error: No GCP Project ID set. Pass --project <ID> or run 'gcloud config set project <ID>'." >&2
  exit 1
fi

echo "=== Dying Horizon GCP Cloud Run Deployment ==="
echo "Account      : ${ACTIVE_ACCOUNT}"
echo "Project      : ${PROJECT_ID}"
echo "Region       : ${REGION}"
echo "Service      : ${SERVICE_NAME}"
echo "Artifact Repo: ${REPO_NAME}"
echo "World Config : Seed=${WORLD_SEED}, Chunks=${CHUNKS_X}x${CHUNKS_Y}, MaxPlayers=${MAX_PLAYERS}, TickRate=${TICK_RATE}Hz, AOI=${AOI_RADIUS}, PvP=${PVP_ENABLED}"
echo ""

# 3. Enable required APIs
if [[ "${SKIP_API_ENABLE}" == "false" ]]; then
  echo "[1/4] Enabling required GCP APIs (Cloud Run, Cloud Build, Artifact Registry)..."
  gcloud services enable \
    run.googleapis.com \
    cloudbuild.googleapis.com \
    artifactregistry.googleapis.com \
    --project="${PROJECT_ID}"
else
  echo "[1/4] Skipping API enablement (--skip-api-enable specified)."
fi

# 4. Ensure Artifact Registry repository exists
echo "[2/4] Ensuring Artifact Registry repository '${REPO_NAME}' exists in '${REGION}'..."
if ! gcloud artifacts repositories describe "${REPO_NAME}" \
  --location="${REGION}" \
  --project="${PROJECT_ID}" >/dev/null 2>&1; then
  echo "      Creating Artifact Registry repository '${REPO_NAME}'..."
  gcloud artifacts repositories create "${REPO_NAME}" \
    --repository-format=docker \
    --location="${REGION}" \
    --description="Dying Horizon dedicated server container images" \
    --project="${PROJECT_ID}"
else
  echo "      Repository '${REPO_NAME}' already exists."
fi

# 5. Build & deploy via Cloud Build from repo root
echo "[3/4] Submitting Cloud Build & deploying to Cloud Run..."
SUBSTITUTIONS="_REGION=${REGION},_SERVICE=${SERVICE_NAME},_REPO=${REPO_NAME},_WORLD_SEED=${WORLD_SEED},_CHUNKS_X=${CHUNKS_X},_CHUNKS_Y=${CHUNKS_Y},_MAX_PLAYERS=${MAX_PLAYERS},_TICK_RATE=${TICK_RATE},_AOI_RADIUS=${AOI_RADIUS},_PVP_ENABLED=${PVP_ENABLED}"

BUILD_ARGS=(
  builds submit
  "--project=${PROJECT_ID}"
  "--config=Deploy/gcp/cloudbuild.yaml"
  "--substitutions=${SUBSTITUTIONS}"
)
if [[ -f "${REPO_ROOT}/.dockerignore" ]]; then
  BUILD_ARGS+=("--ignore-file=.dockerignore")
fi
BUILD_ARGS+=(".")

(
  cd "${REPO_ROOT}"
  gcloud "${BUILD_ARGS[@]}"
)

# 6. Fetch live service URL and print endpoints
echo "[4/4] Retrieving live Cloud Run service URL..."
SERVICE_URL="$(gcloud run services describe "${SERVICE_NAME}" \
  --region="${REGION}" \
  --project="${PROJECT_ID}" \
  --format='value(status.url)')"
SERVICE_URL="${SERVICE_URL%/}"
WS_URL="${SERVICE_URL/https:\/\//wss:\/\/}/ws"

echo ""
echo "=== Deployment Complete ==="
echo "Unity WebSocket URL : ${WS_URL}"
echo "Status Endpoint     : ${SERVICE_URL}/status"
echo "Health Endpoint     : ${SERVICE_URL}/healthz"
echo "Ready Endpoint      : ${SERVICE_URL}/readyz"
echo "Metrics Endpoint    : ${SERVICE_URL}/metrics"
echo ""
echo "Unity ClientConfig  : Set ServerUrl = ${WS_URL}"
echo "Unity CLI override  : -serverUrl=${WS_URL}"
