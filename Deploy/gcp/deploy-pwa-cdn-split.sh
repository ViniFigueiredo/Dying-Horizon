#!/usr/bin/env bash
# Dying Horizon â€” Tier-2 Split GCS + Cloud CDN & Cloud Run Deploy (Bash)
# Usage:
#   ./Deploy/gcp/deploy-pwa-cdn-split.sh --project <PROJECT> --bucket <GCS_BUCKET>
#   ./Deploy/gcp/deploy-pwa-cdn-split.sh --project my-proj --bucket dh-pwa-prod --deploy-server-first

set -euo pipefail

PROJECT_ID="${PROJECT_ID:-}"
BUCKET_NAME=""
BUCKET_LOCATION="US"
REGION="${REGION:-us-central1}"
SERVICE_NAME="${SERVICE_NAME:-dying-horizon-server}"
SERVER_WS_URL=""
WEBGL_BUILD_DIR="Build/WebGL"
DEPLOY_SERVER_FIRST=false
SKIP_API_ENABLE=false

usage() {
  cat <<'EOF'
Usage: deploy-pwa-cdn-split.sh --bucket BUCKET [OPTIONS]

Options:
  --project ID             GCP Project ID (defaults to active gcloud config project)
  --bucket NAME            Globally unique GCS bucket name (required)
  --bucket-location LOC    GCS bucket location (default: US)
  --region REGION          Cloud Run region (default: us-central1)
  --service NAME           Cloud Run service name (default: dying-horizon-server)
  --server-ws-url URL      Explicit wss://<host>/ws URL (skips Cloud Run lookup)
  --webgl-dir DIR          Unity WebGL build folder (default: Build/WebGL)
  --deploy-server-first    Deploy Cloud Run server before uploading PWA to GCS
  --skip-api-enable        Skip 'gcloud services enable'
  -h, --help               Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --project) PROJECT_ID="$2"; shift 2 ;;
    --bucket) BUCKET_NAME="$2"; shift 2 ;;
    --bucket-location) BUCKET_LOCATION="$2"; shift 2 ;;
    --region) REGION="$2"; shift 2 ;;
    --service) SERVICE_NAME="$2"; shift 2 ;;
    --server-ws-url) SERVER_WS_URL="$2"; shift 2 ;;
    --webgl-dir) WEBGL_BUILD_DIR="$2"; shift 2 ;;
    --deploy-server-first) DEPLOY_SERVER_FIRST=true; shift ;;
    --skip-api-enable) SKIP_API_ENABLE=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Error: unknown argument '$1'" >&2; usage; exit 1 ;;
  esac
done

if [[ -z "${BUCKET_NAME}" ]]; then
  echo "Error: --bucket <BUCKET_NAME> is required." >&2
  usage
  exit 1
fi

if ! command -v gcloud >/dev/null 2>&1; then
  echo "Error: Google Cloud CLI ('gcloud') is not installed." >&2
  exit 1
fi

if [[ -z "${PROJECT_ID}" ]]; then
  PROJECT_ID="$(gcloud config get-value project 2>/dev/null || true)"
  [[ "${PROJECT_ID}" == "(unset)" ]] && PROJECT_ID=""
fi
if [[ -z "${PROJECT_ID}" ]]; then
  echo "Error: GCP Project ID is required (--project or 'gcloud config set project')." >&2
  exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
RELEASE_DIR="${REPO_ROOT}/Build/WebGL-Release-CDN"

get_mime_type() {
  local fname="$1"
  local inner="${fname}"
  if [[ "${inner}" == *.br || "${inner}" == *.gz ]]; then
    inner="${inner%???}"
  fi
  local lower="${inner,,}"
  case "${lower}" in
    *.wasm) echo "application/wasm" ;;
    *.js|*.mjs) echo "application/javascript; charset=utf-8" ;;
    *.data) echo "application/octet-stream" ;;
    *.webmanifest) echo "application/manifest+json; charset=utf-8" ;;
    *.json) echo "application/json; charset=utf-8" ;;
    *.html|*.htm) echo "text/html; charset=utf-8" ;;
    *.css) echo "text/css; charset=utf-8" ;;
    *.png) echo "image/png" ;;
    *.jpg|*.jpeg) echo "image/jpeg" ;;
    *.webp) echo "image/webp" ;;
    *.svg) echo "image/svg+xml" ;;
    *.ico) echo "image/x-icon" ;;
    *) echo "application/octet-stream" ;;
  esac
}

is_hashed_filename() {
  local fname="$1"
  [[ "${fname,,}" =~ (^|[._-])[0-9a-f]{8,}\. ]]
}

echo "====================================================================="
echo " Dying Horizon â€” Tier-2 Split GCS + Cloud CDN & Cloud Run Deploy"
echo "====================================================================="
echo "Project : ${PROJECT_ID}"
echo "Bucket  : gs://${BUCKET_NAME} (${BUCKET_LOCATION})"
echo "Server  : ${SERVICE_NAME} (${REGION})"
echo ""

# -----------------------------------------------------------------------------
# STEP 1/5: Deploy or Fetch Cloud Run Game Server WebSocket URL (wss://.../ws)
# -----------------------------------------------------------------------------
echo "[Step 1/5] Resolving authoritative Cloud Run game server wss:// URL..."
if [[ "${DEPLOY_SERVER_FIRST}" == "true" ]]; then
  bash "${SCRIPT_DIR}/deploy-cloudrun.sh" --project "${PROJECT_ID}" --region "${REGION}" --service "${SERVICE_NAME}"
fi

if [[ -z "${SERVER_WS_URL}" ]]; then
  SERVICE_URL="$(gcloud run services describe "${SERVICE_NAME}" \
    --region="${REGION}" \
    --project="${PROJECT_ID}" \
    --format='value(status.url)' 2>/dev/null || true)"
  if [[ -z "${SERVICE_URL}" ]]; then
    echo "Error: Cloud Run service '${SERVICE_NAME}' not found in '${REGION}'. Pass --deploy-server-first or --server-ws-url." >&2
    exit 1
  fi
  SERVICE_URL="${SERVICE_URL%/}"
  SERVER_WS_URL="${SERVICE_URL/https:\/\//wss:\/\/}/ws"
fi
echo "           Game Server WSS : ${SERVER_WS_URL}"
echo ""

# -----------------------------------------------------------------------------
# STEP 2/5: Stage PWA Release with config.js pointing to wss:// Cloud Run
# -----------------------------------------------------------------------------
echo "[Step 2/5] Staging PWA release with config.js -> ${SERVER_WS_URL} ..."
bash "${SCRIPT_DIR}/prepare-pwa-release.sh" \
  --source "${WEBGL_BUILD_DIR}" \
  --output "${RELEASE_DIR}" \
  --server-url "${SERVER_WS_URL}" \
  --skip-compression
echo ""

# -----------------------------------------------------------------------------
# STEP 3/5: Create/Configure GCS Bucket (Website, Public Read, CORS)
# -----------------------------------------------------------------------------
echo "[Step 3/5] Configuring GCS bucket gs://${BUCKET_NAME} ..."
if [[ "${SKIP_API_ENABLE}" == "false" ]]; then
  gcloud services enable storage.googleapis.com compute.googleapis.com --project="${PROJECT_ID}"
fi

if ! gcloud storage buckets describe "gs://${BUCKET_NAME}" --project="${PROJECT_ID}" >/dev/null 2>&1; then
  echo "           Creating bucket gs://${BUCKET_NAME} in ${BUCKET_LOCATION}..."
  gcloud storage buckets create "gs://${BUCKET_NAME}" \
    --project="${PROJECT_ID}" \
    --location="${BUCKET_LOCATION}" \
    --uniform-bucket-level-access
fi

gcloud storage buckets update "gs://${BUCKET_NAME}" \
  --web-main-page-suffix=index.html \
  --web-error-page=index.html

gcloud storage buckets add-iam-policy-binding "gs://${BUCKET_NAME}" \
  --member=allUsers \
  --role=roles/storage.objectViewer

CORS_TMP="$(mktemp)"
trap 'rm -f "${CORS_TMP}"' EXIT
cat > "${CORS_TMP}" <<'EOF'
[
  {
    "origin": ["*"],
    "method": ["GET", "HEAD", "OPTIONS"],
    "responseHeader": ["Content-Type", "Content-Encoding", "Cache-Control", "ETag"],
    "maxAgeSeconds": 3600
  }
]
EOF
gcloud storage buckets update "gs://${BUCKET_NAME}" --cors-file="${CORS_TMP}"
echo ""

# -----------------------------------------------------------------------------
# STEP 4/5: Upload Assets in Strict Cache-Control & Content-Encoding Tiers
# -----------------------------------------------------------------------------
echo "[Step 4/5] Uploading PWA assets in strict header tiers to gs://${BUCKET_NAME} ..."
SW_FILE=""

while IFS= read -r -d '' file; do
  rel="${file#"${RELEASE_DIR}/"}"
  if [[ "${rel}" == "sw.js" ]]; then
    SW_FILE="${file}"
    continue
  fi

  fname="$(basename "${file}")"
  mime="$(get_mime_type "${fname}")"
  encoding=""
  if [[ "${fname}" == *.br ]]; then
    encoding="br"
  elif [[ "${fname}" == *.gz ]]; then
    encoding="gzip"
  fi

  if is_hashed_filename "${fname}"; then
    cache_control="public, max-age=31536000, immutable"
  elif [[ "${fname}" == "index.html" || "${fname}" == "manifest.webmanifest" || "${fname}" == "config.js" || "${fname}" == *.json ]]; then
    cache_control="no-cache, must-revalidate"
  else
    cache_control="public, max-age=86400, stale-while-revalidate=604800"
  fi

  CP_ARGS=(
    storage cp
    "${file}"
    "gs://${BUCKET_NAME}/${rel}"
    "--cache-control=${cache_control}"
    "--content-type=${mime}"
  )
  if [[ -n "${encoding}" ]]; then
    CP_ARGS+=("--content-encoding=${encoding}")
  fi

  printf "           UPLOAD %-44s [%s] %s\n" "${rel}" "${mime}" "${cache_control}"
  gcloud "${CP_ARGS[@]}"
done < <(find "${RELEASE_DIR}" -type f -print0)

if [[ -n "${SW_FILE}" ]]; then
  echo "           UPLOAD sw.js (atomic final step)                   [no-cache, no-store, must-revalidate]"
  gcloud storage cp "${SW_FILE}" "gs://${BUCKET_NAME}/sw.js" \
    --cache-control="no-cache, no-store, must-revalidate" \
    --content-type="application/javascript; charset=utf-8"
fi
echo ""

# -----------------------------------------------------------------------------
# STEP 5/5: Cloud CDN HTTPS Load Balancer + Custom Domain Instructions
# -----------------------------------------------------------------------------
echo "[Step 5/5] GCS upload complete! Attach Cloud CDN + Custom HTTPS Domain:"
echo ""
echo "  Direct GCS Public URL (testing) : https://storage.googleapis.com/${BUCKET_NAME}/index.html"
echo "  Wired Authoritative WebSocket   : ${SERVER_WS_URL}"
echo ""
cat <<EOF
  To enable Global Edge Cloud CDN + Custom Domain (e.g. play.yourdomain.com):

  # 1. Create a Cloud CDN-enabled backend bucket
  gcloud compute backend-buckets create dying-horizon-pwa-backend \\
    --gcs-bucket-name=${BUCKET_NAME} \\
    --enable-cdn \\
    --project=${PROJECT_ID}

  # 2. Create URL map + Google-managed SSL certificate + HTTPS proxy
  gcloud compute url-maps create dying-horizon-pwa-map \\
    --default-backend-bucket=dying-horizon-pwa-backend \\
    --project=${PROJECT_ID}

  gcloud compute ssl-certificates create dying-horizon-pwa-cert \\
    --domains=play.yourdomain.com \\
    --global --project=${PROJECT_ID}

  gcloud compute target-https-proxies create dying-horizon-pwa-proxy \\
    --url-map=dying-horizon-pwa-map \\
    --ssl-certificates=dying-horizon-pwa-cert \\
    --global --project=${PROJECT_ID}

  # 3. Reserve global static IP & create forwarding rule (point DNS A record to this IP)
  gcloud compute addresses create dying-horizon-pwa-ip --global --project=${PROJECT_ID}
  gcloud compute forwarding-rules create dying-horizon-pwa-https \\
    --address=dying-horizon-pwa-ip \\
    --global \\
    --target-https-proxy=dying-horizon-pwa-proxy \\
    --ports=443 \\
    --project=${PROJECT_ID}

  # 4. Invalidate index.html / sw.js edge cache after future deploys:
  gcloud compute url-maps invalidate-cdn-cache dying-horizon-pwa-map \\
    --path="/index.html" --path="/sw.js" --path="/manifest.webmanifest" --path="/config.js" \\
    --project=${PROJECT_ID}
EOF
