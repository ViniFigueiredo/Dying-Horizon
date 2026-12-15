#!/usr/bin/env bash
# Dying Horizon â€” Optional GCP Compute Engine (Container-Optimized OS) Deploy
# Use this scale-out deployment when you need:
#   - Unbounded WebSocket sessions (>60 min Cloud Run request timeout)
#   - Direct VM networking & future UDP transport (port 7777/udp)
#   - Dedicated persistent VM resources (default: e2-standard-2)
#
# Usage:
#   ./Deploy/gcp/deploy-gce.sh --project <YOUR_GCP_PROJECT>
#   ./Deploy/gcp/deploy-gce.sh --project my-proj --zone southamerica-east1-a

set -euo pipefail

PROJECT_ID="${PROJECT_ID:-}"
ZONE="${ZONE:-us-central1-a}"
REGION="${REGION:-}"
INSTANCE_NAME="${INSTANCE_NAME:-dying-horizon-vm}"
MACHINE_TYPE="${MACHINE_TYPE:-e2-standard-2}"
REPO_NAME="${REPO_NAME:-dying-horizon}"
IMAGE_NAME="${IMAGE_NAME:-dying-horizon-server}"
TCP_PORT="${DH_PORT:-8080}"
UDP_PORT="${DH_UDP_PORT:-7777}"
WORLD_SEED="${DH_WORLD_SEED:-2026}"
CHUNKS_X="${DH_CHUNKS_X:-16}"
CHUNKS_Y="${DH_CHUNKS_Y:-16}"
MAX_PLAYERS="${DH_MAX_PLAYERS:-100}"
TICK_RATE="${DH_TICK_RATE:-20}"
AOI_RADIUS="${DH_AOI_RADIUS:-28}"
PVP_ENABLED="${DH_PVP_ENABLED:-false}"
FIREWALL_RULE="allow-dying-horizon-server"
NETWORK_TAG="dying-horizon-server"

usage() {
  cat <<'EOF'
Usage: deploy-gce.sh [OPTIONS]

Options:
  --project ID         GCP Project ID (defaults to active gcloud config project)
  --zone ZONE          GCE zone (default: us-central1-a)
  --region REGION      Artifact Registry region (defaults to zone's parent region)
  --instance NAME      GCE VM instance name (default: dying-horizon-vm)
  --machine-type TYPE  GCE machine type (default: e2-standard-2)
  --repo NAME          Artifact Registry repo name (default: dying-horizon)
  --image-name NAME    Container image name (default: dying-horizon-server)
  --port INT           TCP HTTP/WebSocket port (default: 8080)
  --udp-port INT       Optional future UDP gameplay port (default: 7777)
  --seed INT           Deterministic world seed (default: 2026)
  --chunks-x INT       World width in chunks, 4..32 (default: 16)
  --chunks-y INT       World height in chunks, 4..32 (default: 16)
  --max-players INT    Max simultaneous players (default: 100)
  --tick-rate INT      Simulation tick rate in Hz (default: 20)
  --aoi-radius INT     Spatial AOI enter radius in tiles (default: 28)
  --pvp BOOL           Enable PvP friendly fire: true|false (default: false)
  -h, --help           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --project) PROJECT_ID="$2"; shift 2 ;;
    --zone) ZONE="$2"; shift 2 ;;
    --region) REGION="$2"; shift 2 ;;
    --instance) INSTANCE_NAME="$2"; shift 2 ;;
    --machine-type) MACHINE_TYPE="$2"; shift 2 ;;
    --repo) REPO_NAME="$2"; shift 2 ;;
    --image-name) IMAGE_NAME="$2"; shift 2 ;;
    --port) TCP_PORT="$2"; shift 2 ;;
    --udp-port) UDP_PORT="$2"; shift 2 ;;
    --seed) WORLD_SEED="$2"; shift 2 ;;
    --chunks-x) CHUNKS_X="$2"; shift 2 ;;
    --chunks-y) CHUNKS_Y="$2"; shift 2 ;;
    --max-players) MAX_PLAYERS="$2"; shift 2 ;;
    --tick-rate) TICK_RATE="$2"; shift 2 ;;
    --aoi-radius) AOI_RADIUS="$2"; shift 2 ;;
    --pvp) PVP_ENABLED="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Error: unknown argument '$1'" >&2; usage; exit 1 ;;
  esac
done

if [[ -z "${REGION}" ]]; then
  REGION="${ZONE%-*}"
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

if [[ ! -f "${REPO_ROOT}/Server/Dockerfile" ]]; then
  echo "Error: Server/Dockerfile not found under ${REPO_ROOT}" >&2
  exit 1
fi

if ! command -v gcloud >/dev/null 2>&1; then
  echo "Error: Google Cloud CLI ('gcloud') is not installed or not on PATH." >&2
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

IMAGE_TAG="$(date -u +%Y%m%d-%H%M%S)"
IMAGE_URI="${REGION}-docker.pkg.dev/${PROJECT_ID}/${REPO_NAME}/${IMAGE_NAME}:${IMAGE_TAG}"
IMAGE_LATEST="${REGION}-docker.pkg.dev/${PROJECT_ID}/${REPO_NAME}/${IMAGE_NAME}:latest"

echo "=== Dying Horizon GCP Compute Engine (COS) Deployment ==="
echo "Project      : ${PROJECT_ID}"
echo "Zone / Region: ${ZONE} (${REGION})"
echo "Instance     : ${INSTANCE_NAME} (${MACHINE_TYPE})"
echo "Image        : ${IMAGE_URI}"
echo "Ports        : TCP ${TCP_PORT} (WS/HTTP), UDP ${UDP_PORT} (future transport)"
echo ""

# 1. Enable required APIs
echo "[1/5] Enabling required GCP APIs..."
gcloud services enable \
  compute.googleapis.com \
  cloudbuild.googleapis.com \
  artifactregistry.googleapis.com \
  --project="${PROJECT_ID}"

# 2. Ensure Artifact Registry repository exists
echo "[2/5] Ensuring Artifact Registry repository '${REPO_NAME}' exists in '${REGION}'..."
if ! gcloud artifacts repositories describe "${REPO_NAME}" \
  --location="${REGION}" \
  --project="${PROJECT_ID}" >/dev/null 2>&1; then
  gcloud artifacts repositories create "${REPO_NAME}" \
    --repository-format=docker \
    --location="${REGION}" \
    --description="Dying Horizon dedicated server container images" \
    --project="${PROJECT_ID}"
fi

# 3. Build & push Server/Dockerfile remotely via Cloud Build (no local Docker required)
echo "[3/5] Building and pushing container image via Cloud Build..."
TMP_BUILD_CONFIG="$(mktemp)"
trap 'rm -f "${TMP_BUILD_CONFIG}"' EXIT

cat > "${TMP_BUILD_CONFIG}" <<EOF
steps:
  - name: "gcr.io/cloud-builders/docker"
    args:
      - "build"
      - "-f"
      - "Server/Dockerfile"
      - "-t"
      - "${IMAGE_URI}"
      - "-t"
      - "${IMAGE_LATEST}"
      - "."
images:
  - "${IMAGE_URI}"
  - "${IMAGE_LATEST}"
options:
  logging: CLOUD_LOGGING_ONLY
EOF

BUILD_ARGS=(
  builds submit
  "--project=${PROJECT_ID}"
  "--config=${TMP_BUILD_CONFIG}"
)
if [[ -f "${REPO_ROOT}/.dockerignore" ]]; then
  BUILD_ARGS+=("--ignore-file=.dockerignore")
fi
BUILD_ARGS+=(".")

(
  cd "${REPO_ROOT}"
  gcloud "${BUILD_ARGS[@]}"
)

# 4. Ensure VPC firewall rule opens TCP 8080 and UDP 7777 for tagged instances
echo "[4/5] Ensuring VPC firewall rule '${FIREWALL_RULE}' exists..."
if ! gcloud compute firewall-rules describe "${FIREWALL_RULE}" \
  --project="${PROJECT_ID}" >/dev/null 2>&1; then
  gcloud compute firewall-rules create "${FIREWALL_RULE}" \
    --project="${PROJECT_ID}" \
    --direction=INGRESS \
    --priority=1000 \
    --network=default \
    --action=ALLOW \
    --rules="tcp:${TCP_PORT},udp:${UDP_PORT}" \
    --source-ranges="0.0.0.0/0" \
    --target-tags="${NETWORK_TAG}" \
    --description="Allow Dying Horizon WebSocket/HTTP and future UDP game traffic"
else
  echo "      Firewall rule '${FIREWALL_RULE}' already exists."
fi

# 5. Create or update Container-Optimized OS VM
CONTAINER_ENV="ASPNETCORE_URLS=http://+:${TCP_PORT},PORT=${TCP_PORT},DH_PORT=${TCP_PORT},DH_WORLD_SEED=${WORLD_SEED},DH_CHUNKS_X=${CHUNKS_X},DH_CHUNKS_Y=${CHUNKS_Y},DH_MAX_PLAYERS=${MAX_PLAYERS},DH_TICK_RATE=${TICK_RATE},DH_AOI_RADIUS=${AOI_RADIUS},DH_PVP_ENABLED=${PVP_ENABLED}"

echo "[5/5] Deploying Container-Optimized OS VM '${INSTANCE_NAME}'..."
if gcloud compute instances describe "${INSTANCE_NAME}" \
  --zone="${ZONE}" \
  --project="${PROJECT_ID}" >/dev/null 2>&1; then
  echo "      VM already exists â€” updating container image and environment..."
  gcloud compute instances update-container "${INSTANCE_NAME}" \
    --zone="${ZONE}" \
    --project="${PROJECT_ID}" \
    --container-image="${IMAGE_URI}" \
    --container-restart-policy=always \
    --container-env="${CONTAINER_ENV}"
else
  echo "      Creating new Container-Optimized OS VM..."
  gcloud compute instances create-with-container "${INSTANCE_NAME}" \
    --zone="${ZONE}" \
    --project="${PROJECT_ID}" \
    --machine-type="${MACHINE_TYPE}" \
    --tags="${NETWORK_TAG}" \
    --scopes="https://www.googleapis.com/auth/cloud-platform" \
    --container-image="${IMAGE_URI}" \
    --container-restart-policy=always \
    --container-env="${CONTAINER_ENV}"
fi

EXTERNAL_IP="$(gcloud compute instances describe "${INSTANCE_NAME}" \
  --zone="${ZONE}" \
  --project="${PROJECT_ID}" \
  --format='value(networkInterfaces[0].accessConfigs[0].natIP)')"

echo ""
echo "=== GCE Deployment Complete ==="
echo "External IP         : ${EXTERNAL_IP}"
echo "Unity WebSocket URL : ws://${EXTERNAL_IP}:${TCP_PORT}/ws"
echo "Status Endpoint     : http://${EXTERNAL_IP}:${TCP_PORT}/status"
echo "Health Endpoint     : http://${EXTERNAL_IP}:${TCP_PORT}/healthz"
echo "Metrics Endpoint    : http://${EXTERNAL_IP}:${TCP_PORT}/metrics"
echo ""
echo "Note: For TLS (wss://) on GCE, attach a domain behind a Cloud Load Balancer or Caddy reverse proxy."
echo "To stop billing when idle: gcloud compute instances stop ${INSTANCE_NAME} --zone=${ZONE} --project=${PROJECT_ID}"
