#!/usr/bin/env bash
# Dying Horizon â€” Guided 5-Step Single-Origin PWA + Server GCP Cloud Run Deploy
# Usage:
#   ./Deploy/gcp/deploy-pwa-cloudrun.sh --project <YOUR_GCP_PROJECT>
#   ./Deploy/gcp/deploy-pwa-cloudrun.sh --project my-proj --region southamerica-east1 --max-players 100

set -euo pipefail

PROJECT_ID="${PROJECT_ID:-}"
REGION="${REGION:-us-central1}"
SERVICE_NAME="${SERVICE_NAME:-dying-horizon-server}"
REPO_NAME="${REPO_NAME:-dying-horizon}"
WEBGL_BUILD_DIR="Build/WebGL"
WORLD_SEED="${DH_WORLD_SEED:-2026}"
CHUNKS_X="${DH_CHUNKS_X:-16}"
CHUNKS_Y="${DH_CHUNKS_Y:-16}"
MAX_PLAYERS="${DH_MAX_PLAYERS:-100}"
TICK_RATE="${DH_TICK_RATE:-20}"
AOI_RADIUS="${DH_AOI_RADIUS:-28}"
PVP_ENABLED="${DH_PVP_ENABLED:-false}"
ALLOWED_ORIGINS="${DH_ALLOWED_ORIGINS:-*}"
SKIP_STAGE=false
SKIP_API_ENABLE=false
SKIP_VERIFY=false

usage() {
  cat <<'EOF'
Usage: deploy-pwa-cloudrun.sh [OPTIONS]

Options:
  --project ID           GCP Project ID (defaults to active gcloud config project)
  --region REGION        GCP region (default: us-central1)
  --service NAME         Cloud Run service name (default: dying-horizon-server)
  --repo NAME            Artifact Registry Docker repo name (default: dying-horizon)
  --webgl-dir DIR        Unity WebGL build directory (default: Build/WebGL)
  --seed INT             Deterministic world seed (default: 2026)
  --chunks-x INT         World width in chunks, 4..32 (default: 16)
  --chunks-y INT         World height in chunks, 4..32 (default: 16)
  --max-players INT      Max simultaneous players (default: 100)
  --tick-rate INT        Simulation tick rate in Hz (default: 20)
  --aoi-radius INT       Spatial AOI enter radius in tiles (default: 28)
  --pvp BOOL             Enable PvP friendly fire: true|false (default: false)
  --allowed-origins STR  CORS AllowedOrigins (default: *)
  --skip-stage           Skip prepare-pwa-release.sh (use existing wwwroot/)
  --skip-api-enable      Skip 'gcloud services enable'
  --skip-verify          Skip post-deploy live HTTPS verification
  -h, --help             Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --project) PROJECT_ID="$2"; shift 2 ;;
    --region) REGION="$2"; shift 2 ;;
    --service) SERVICE_NAME="$2"; shift 2 ;;
    --repo) REPO_NAME="$2"; shift 2 ;;
    --webgl-dir) WEBGL_BUILD_DIR="$2"; shift 2 ;;
    --seed) WORLD_SEED="$2"; shift 2 ;;
    --chunks-x) CHUNKS_X="$2"; shift 2 ;;
    --chunks-y) CHUNKS_Y="$2"; shift 2 ;;
    --max-players) MAX_PLAYERS="$2"; shift 2 ;;
    --tick-rate) TICK_RATE="$2"; shift 2 ;;
    --aoi-radius) AOI_RADIUS="$2"; shift 2 ;;
    --pvp) PVP_ENABLED="$2"; shift 2 ;;
    --allowed-origins) ALLOWED_ORIGINS="$2"; shift 2 ;;
    --skip-stage) SKIP_STAGE=true; shift ;;
    --skip-api-enable) SKIP_API_ENABLE=true; shift ;;
    --skip-verify) SKIP_VERIFY=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Error: unknown argument '$1'" >&2; usage; exit 1 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
WWWROOT_DIR="${REPO_ROOT}/Server/DyingHorizon.Server/wwwroot"

echo "====================================================================="
echo " Dying Horizon â€” Guided Single-Origin PWA + Server GCP Cloud Run Deploy"
echo "====================================================================="
echo ""

# -----------------------------------------------------------------------------
# STEP 1/5: Stage Optimized Unity WebGL PWA Release into wwwroot/
# -----------------------------------------------------------------------------
echo "[Step 1/5] Staging optimized Unity WebGL PWA release..."
if [[ "${SKIP_STAGE}" == "false" ]]; then
  bash "${SCRIPT_DIR}/prepare-pwa-release.sh" --source "${WEBGL_BUILD_DIR}" --copy-to-wwwroot
else
  echo "           Skipping staging (--skip-stage). Verifying wwwroot/..."
  if [[ ! -f "${WWWROOT_DIR}/index.html" ]]; then
    echo "Error: ${WWWROOT_DIR}/index.html not found. Run without --skip-stage first." >&2
    exit 1
  fi
fi
echo ""

# -----------------------------------------------------------------------------
# STEP 2/5: Check gcloud CLI, Active Account, Project & Enable Required APIs
# -----------------------------------------------------------------------------
echo "[Step 2/5] Checking gcloud CLI, authentication, project & GCP APIs..."
if ! command -v gcloud >/dev/null 2>&1; then
  echo "Error: Google Cloud CLI ('gcloud') is not installed." >&2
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
  read -r -p "Enter your GCP Project ID: " PROJECT_ID
fi
if [[ -z "${PROJECT_ID}" ]]; then
  echo "Error: GCP Project ID is required." >&2
  exit 1
fi

echo "           Account : ${ACTIVE_ACCOUNT}"
echo "           Project : ${PROJECT_ID}"
echo "           Region  : ${REGION}"
echo "           Service : ${SERVICE_NAME}"
echo "           World   : Seed=${WORLD_SEED}, Chunks=${CHUNKS_X}x${CHUNKS_Y}, MaxPlayers=${MAX_PLAYERS}, Tick=${TICK_RATE}Hz, PvP=${PVP_ENABLED}"

if [[ "${SKIP_API_ENABLE}" == "false" ]]; then
  gcloud services enable \
    run.googleapis.com \
    cloudbuild.googleapis.com \
    artifactregistry.googleapis.com \
    --project="${PROJECT_ID}"
else
  echo "           Skipping API enablement (--skip-api-enable)."
fi
echo ""

# -----------------------------------------------------------------------------
# STEP 3/5: Ensure Artifact Registry Repo Exists & Submit Cloud Build
# -----------------------------------------------------------------------------
echo "[Step 3/5] Ensuring Artifact Registry repo '${REPO_NAME}' & submitting Cloud Build..."
if ! gcloud artifacts repositories describe "${REPO_NAME}" \
  --location="${REGION}" \
  --project="${PROJECT_ID}" >/dev/null 2>&1; then
  gcloud artifacts repositories create "${REPO_NAME}" \
    --repository-format=docker \
    --location="${REGION}" \
    --description="Dying Horizon PWA + Authoritative Server containers" \
    --project="${PROJECT_ID}"
fi

SUBSTITUTIONS="_REGION=${REGION},_SERVICE=${SERVICE_NAME},_REPO=${REPO_NAME},_WORLD_SEED=${WORLD_SEED},_CHUNKS_X=${CHUNKS_X},_CHUNKS_Y=${CHUNKS_Y},_MAX_PLAYERS=${MAX_PLAYERS},_TICK_RATE=${TICK_RATE},_AOI_RADIUS=${AOI_RADIUS},_PVP_ENABLED=${PVP_ENABLED},_PWA_ROOT=wwwroot,_ALLOWED_ORIGINS=${ALLOWED_ORIGINS}"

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
echo ""

# -----------------------------------------------------------------------------
# STEP 4/5: Confirm Cloud Run Service URL & Single-Origin Configuration
# -----------------------------------------------------------------------------
echo "[Step 4/5] Verifying Cloud Run service deployment..."
SERVICE_URL="$(gcloud run services describe "${SERVICE_NAME}" \
  --region="${REGION}" \
  --project="${PROJECT_ID}" \
  --format='value(status.url)')"
SERVICE_URL="${SERVICE_URL%/}"
WS_URL="${SERVICE_URL/https:\/\//wss:\/\/}/ws"
echo "           Live HTTPS Origin : ${SERVICE_URL}"
echo "           Live WSS Endpoint : ${WS_URL}"
echo ""

# -----------------------------------------------------------------------------
# STEP 5/5: Automated Post-Deploy Live HTTPS Verification
# -----------------------------------------------------------------------------
if [[ "${SKIP_VERIFY}" == "false" ]]; then
  echo "[Step 5/5] Running automated post-deploy live HTTPS verification..."
  if ! command -v curl >/dev/null 2>&1; then
    echo "           Warning: curl not found; skipping live HTTP verification."
  else
    curl -fsS "${SERVICE_URL}/healthz" >/dev/null
    echo "           [PASS] GET /healthz -> 200 OK"

    curl -fsS "${SERVICE_URL}/manifest.webmanifest" >/dev/null
    echo "           [PASS] GET /manifest.webmanifest -> 200 OK"

    SW_HEADERS="$(curl -fsSI "${SERVICE_URL}/sw.js")"
    if ! echo "${SW_HEADERS}" | grep -iq "cache-control:.*no-cache"; then
      echo "Error: /sw.js is missing 'Cache-Control: no-cache'." >&2
      echo "${SW_HEADERS}" >&2
      exit 1
    fi
    echo "           [PASS] HEAD /sw.js -> 200 OK (no-cache verified)"

    WASM_BR_FILE="$(find "${WWWROOT_DIR}/Build" -maxdepth 1 -type f -name '*.wasm.br' 2>/dev/null | head -n 1 || true)"
    if [[ -n "${WASM_BR_FILE}" ]]; then
      WASM_NAME="$(basename "${WASM_BR_FILE}")"
      WASM_HEADERS="$(curl -fsSI "${SERVICE_URL}/Build/${WASM_NAME}")"
      if ! echo "${WASM_HEADERS}" | grep -iq "content-encoding:.*br"; then
        echo "Error: /Build/${WASM_NAME} is missing 'Content-Encoding: br'." >&2
        echo "${WASM_HEADERS}" >&2
        exit 1
      fi
      echo "           [PASS] HEAD /Build/${WASM_NAME} -> 200 OK (Content-Encoding: br verified)"
    fi
  fi
else
  echo "[Step 5/5] Skipping live verification (--skip-verify)."
fi

echo ""
echo "====================================================================="
echo " Dying Horizon PWA + Dedicated Server Live on GCP Cloud Run!"
echo "====================================================================="
echo " Play / Install PWA (Mobile & Desktop) : ${SERVICE_URL}/"
echo " Authoritative WebSocket (Auto-Wired)  : ${WS_URL}"
echo " Live World Telemetry                  : ${SERVICE_URL}/status"
echo " Prometheus Metrics                    : ${SERVICE_URL}/metrics"
echo ""
echo " Mobile Tip: Open ${SERVICE_URL}/ in Chrome (Android) or Safari (iOS)"
echo "             and tap 'Install App' / 'Add to Home Screen' for fullscreen play."
