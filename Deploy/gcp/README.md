# Dying Horizon — WebGL PWA & Dedicated Server Deployment Guide (Local + GCP)

This guide covers building, staging, testing locally, and deploying **Dying Horizon** as an installable **Progressive Web App (PWA)** backed by the authoritative `.NET 8` multiplayer ECS server on **Google Cloud Platform (GCP)**.

---

## 1. Deployment Topologies at a Glance

| Topology | Best For | PWA Static Hosting | Authoritative Server | TLS / HTTPS & WSS |
| :--- | :--- | :--- | :--- | :--- |
| **Local Dev / LAN Playtest** | Desktop + phone testing on Wi-Fi | `DyingHorizon.Server` (`wwwroot/`) | `DyingHorizon.Server` (`:8080`) | `http://` / `ws://` |
| **Tier 1 — Single-Origin Cloud Run** *(Recommended)* | University demos, fast zero-ops deploys, 100+ players | `DyingHorizon.Server` (`/` with `.br` & multi-tier cache) | Same Cloud Run instance (`/ws`) | Automatic Google-managed `https://` + `wss://` |
| **Tier 2 — Split GCS + Cloud CDN + Cloud Run** | Global edge caching & massive traffic bursts | Google Cloud Storage + Cloud CDN (`config.js`) | Cloud Run (`/ws`) | Automatic Google-managed SSL on CDN + Cloud Run |
| **Compute Engine COS (`deploy-gce.sh`)** | >60-minute continuous sessions or future UDP (`7777/udp`) | Optional | `e2-standard-2` COS VM | Bring your own TLS / reverse proxy |

---

## 2. Prerequisites

| Scenario | Required Tooling |
| :--- | :--- |
| **Build the Unity WebGL PWA** | Unity 6 (`6000.6.10f1`) with the WebGL Build Support module |
| **Run Server Locally** | `.NET 8 SDK` (or Docker Desktop for `docker compose up --build`) |
| **Deploy to GCP (Tier 1 or Tier 2)** | [Google Cloud CLI (`gcloud`)](https://cloud.google.com/sdk/docs/install) + billing-enabled GCP project (**no local Docker daemon required** — containers build remotely on Cloud Build) |

Authenticate `gcloud` once before cloud deployment:

```bash
gcloud auth login
gcloud config set project YOUR_GCP_PROJECT_ID
```

---

## 3. Step 0 — Build & Stage the Optimized Unity WebGL PWA

1. **Build in Unity 6:**
   - Open the project in Unity 6 (`6000.6.10f1`).
   - Run menu: **`DyingHorizon → WebGL → Build Optimized PWA`** (outputs Brotli-compressed, content-hashed assets to `Build/WebGL/`).
2. **Stage the PWA Release (stamps `sw.js`, pre-compresses app shell, reports mobile bundle size):**
   - **Windows (PowerShell):**
     ```powershell
     .\Deploy\gcp\prepare-pwa-release.ps1 -CopyToServerWwwroot
     ```
   - **Linux / macOS / Bash:**
     ```bash
     chmod +x Deploy/gcp/prepare-pwa-release.sh
     ./Deploy/gcp/prepare-pwa-release.sh --copy-to-wwwroot
     ```
   This script automatically:
   - Computes a deterministic SHA-256 hash over `Build/*` and stamps `CACHE_VERSION` (`dh-pwa-<8hex>`) + the exact `Build/*` precache list into `sw.js`.
   - Pre-compresses app-shell text assets (`index.html`, `manifest.webmanifest`, `pwa.css`, `pwa.js`, `Build/*.loader.js`) to `.br` (if `brotli` / `uv` is available) and `.gz`.
   - Copies the staged release into `Server/DyingHorizon.Server/wwwroot/` so `DyingHorizon.Server` serves `/` and `/ws` from the same origin.
   - Prints a **Mobile Bundle Size Report** with 4G/5G cold-load estimates and warns if total wire size exceeds `15 MB`.

---

## 4. Testing the PWA Locally (Desktop + Phone on LAN)

### Option A: Native `.NET 8` Local Launcher (Fastest)

**Windows (PowerShell):**
```powershell
.\Server\run-local.ps1
```

**Linux / macOS (Bash):**
```bash
./Server/run-local.sh
```

Then open **`http://127.0.0.1:8080/`** in Chrome/Edge/Firefox:
- Desktop automatically uses Keyboard (`WASD`) + Mouse 360° aiming.
- Preview the mobile dual-stick touch overlay on desktop by opening **`http://127.0.0.1:8080/?mobile=1`** or enabling Chrome DevTools Device Toolbar (`Ctrl+Shift+M`).
- **Test on a phone over local Wi-Fi:** find your PC's LAN IP (`ipconfig` / `ifconfig`, e.g., `192.168.1.42`) and open `http://192.168.1.42:8080/` on your phone (ensure Windows Firewall allows inbound TCP `8080` on Private networks). *(Note: Service Worker install prompts require `https://` or `localhost`; use Cloud Run Tier 1 below to test full mobile "Add to Home Screen" installation.)*

### Option B: Local Docker Compose

1. *(Optional)* Copy `.env.example` to `.env` for local overrides (`DH_WORLD_SEED`, `DH_MAX_PLAYERS`, `DH_PWA_ROOT`, `DH_ALLOWED_ORIGINS`):
   ```bash
   cp .env.example .env
   ```
   *(Never commit `.env` — it is blocked by `.gitignore` and `.dockerignore`.)*
2. Build and run from the repository root:
   ```bash
   docker compose up --build
   ```
3. Verify live endpoints:
   - **WebGL PWA:** `http://127.0.0.1:8080/`
   - **WebSocket:** `ws://127.0.0.1:8080/ws`
   - **World Status (JSON):** `http://127.0.0.1:8080/status`
   - **Health / Readiness / Metrics:** `/healthz`, `/readyz`, `/metrics`
4. Stop when finished: `docker compose down`.

---

## 5. Tier 1 — Single-Origin PWA + Server on GCP Cloud Run (Recommended)

Serving both the WebGL PWA (`/`) and the authoritative WebSocket server (`/ws`) from one Cloud Run service gives you:
- **Zero CORS friction** and **automatic `wss://` auto-discovery** (`(https: -> wss:) + location.host + /ws`).
- **Google-managed TLS (`https://`)** required for PWA Service Workers & mobile home-screen installation.
- **Native Brotli (`.wasm.br`, `.data.br`, `.framework.js.br`) + multi-tier `Cache-Control` + `ETag` (`304`)** handled directly by `PwaStaticFileMiddleware`.

### 5.1 One-Time Cloud Build IAM Setup (First Deploy Only)

If your first deploy fails with a Cloud Run permission error, grant Cloud Build permission to deploy Cloud Run services once:

```bash
PROJECT_ID="$(gcloud config get-value project)"
PROJECT_NUMBER="$(gcloud projects describe "$PROJECT_ID" --format='value(projectNumber)')"
CB_SA="${PROJECT_NUMBER}@cloudbuild.gserviceaccount.com"

gcloud projects add-iam-policy-binding "$PROJECT_ID" \
  --member="serviceAccount:${CB_SA}" \
  --role="roles/run.admin"

gcloud projects add-iam-policy-binding "$PROJECT_ID" \
  --member="serviceAccount:${CB_SA}" \
  --role="roles/iam.serviceAccountUser"
```

*(On newer GCP projects where Cloud Build uses `${PROJECT_NUMBER}-compute@developer.gserviceaccount.com`, grant the same two roles to that account if prompted.)*

### 5.2 Guided 5-Step Cloud Run PWA Deploy

**Windows (PowerShell):**
```powershell
.\Deploy\gcp\deploy-pwa-cloudrun.ps1 -ProjectId YOUR_GCP_PROJECT_ID
```

Custom region (e.g., São Paulo for Brazil playtests):
```powershell
.\Deploy\gcp\deploy-pwa-cloudrun.ps1 `
  -ProjectId YOUR_GCP_PROJECT_ID `
  -Region southamerica-east1 `
  -WorldSeed 2026 `
  -MaxPlayers 100
```

**Linux / macOS / WSL / Cloud Shell (Bash):**
```bash
chmod +x Deploy/gcp/deploy-pwa-cloudrun.sh
./Deploy/gcp/deploy-pwa-cloudrun.sh --project YOUR_GCP_PROJECT_ID
```

The 5 automated steps executed by `deploy-pwa-cloudrun`:
1. **Stage PWA:** Validates `Build/WebGL`, stamps `sw.js`, pre-compresses app-shell assets, copies into `Server/DyingHorizon.Server/wwwroot/`, and prints the Mobile Bundle Size Report.
2. **Validate GCP:** Checks `gcloud` CLI, active account, project, and enables `run.googleapis.com`, `cloudbuild.googleapis.com`, and `artifactregistry.googleapis.com`.
3. **Build Container:** Ensures Artifact Registry repo exists and submits `Deploy/gcp/cloudbuild.yaml` (using `.dockerignore`).
4. **Deploy Persistent World:** Deploys Cloud Run with `--min-instances=1 --max-instances=1 --no-cpu-throttling --timeout=3600 --cpu=2 --memory=1Gi --port=8080 --allow-unauthenticated`.
5. **Live HTTPS Verification:** Automatically checks `HTTPS /healthz` (`200`), `HTTPS /manifest.webmanifest` (`200`), `HTTPS /sw.js` (`Cache-Control: no-cache`), and `HEAD /Build/*.wasm.br` (`Content-Encoding: br`), then prints the installable mobile/desktop PWA URL!

### 5.3 Why These Cloud Run Flags Matter

| Flag | Value | Purpose |
| :--- | :--- | :--- |
| `--min-instances` | `1` | Keeps the persistent world warm with zero cold-start disconnects. |
| `--max-instances` | `1` | Guarantees **all players join the exact same authoritative world**. |
| `--no-cpu-throttling` | enabled | Keeps the `20 Hz` ECS simulation loop ticking continuously. |
| `--timeout` | `3600` | Supports continuous 60-minute WebSocket gameplay sessions (`wss://`). |
| `--cpu` / `--memory` | `2` / `1Gi` | Comfortable headroom for 100+ players + static PWA serving. |

---

## 6. Tier 2 — Global Edge CDN Split (GCS + Cloud CDN + Cloud Run)

When you want global edge caching for static Unity WebGL assets while offloading only WebSocket gameplay (`/ws`) to Cloud Run:

**Windows (PowerShell):**
```powershell
.\Deploy\gcp\deploy-pwa-cdn-split.ps1 `
  -ProjectId YOUR_GCP_PROJECT_ID `
  -BucketName dying-horizon-pwa-prod `
  -DeployServerFirst
```

**Linux / macOS / Bash:**
```bash
chmod +x Deploy/gcp/deploy-pwa-cdn-split.sh
./Deploy/gcp/deploy-pwa-cdn-split.sh \
  --project YOUR_GCP_PROJECT_ID \
  --bucket dying-horizon-pwa-prod \
  --deploy-server-first
```

What the 5-step split CDN script automates:
1. Fetches (or deploys via `-DeployServerFirst`) the Cloud Run game server `wss://<service>.run.app/ws` URL.
2. Runs `prepare-pwa-release` injecting `window.DH_CONFIG = { serverUrl: "wss://..." }` into `config.js` and linking it in `index.html`.
3. Creates and configures the GCS bucket (`--uniform-bucket-level-access`, public `roles/storage.objectViewer`, website main/error page `index.html`, CORS policy).
4. Uploads every asset in strict HTTP header tiers using `gcloud storage cp`:
   - Hashed `Build/*.wasm.br`, `*.data.br`, `*.framework.js.br` → `--content-encoding=br`, exact inner `--content-type`, `--cache-control="public, max-age=31536000, immutable"`.
   - App shell (`Build/*.loader.js`, `pwa.js`, `pwa.css`, `icons/*`) → `--cache-control="public, max-age=86400, stale-while-revalidate=604800"`.
   - `index.html`, `manifest.webmanifest`, `config.js` → `--cache-control="no-cache, must-revalidate"`.
   - `sw.js` (uploaded **last** for atomic rollout!) → `--cache-control="no-cache, no-store, must-revalidate"`.
5. Prints the exact `gcloud compute` commands to attach a **Cloud CDN External HTTPS Load Balancer + Google-managed SSL certificate + custom domain** and invalidate edge caches on future releases.

---

## 7. Server-Only Deployments (Native Unity Clients / GCE COS)

- **Dedicated Server Only on Cloud Run (without staging PWA):**
  ```powershell
  .\Deploy\gcp\deploy-cloudrun.ps1 -ProjectId YOUR_GCP_PROJECT_ID
  ```
  ```bash
  ./Deploy/gcp/deploy-cloudrun.sh --project YOUR_GCP_PROJECT_ID
  ```
- **Compute Engine COS (`>60 min` sessions or future UDP `7777/udp`):**
  ```bash
  chmod +x Deploy/gcp/deploy-gce.sh
  ./Deploy/gcp/deploy-gce.sh --project YOUR_GCP_PROJECT_ID --zone us-central1-a
  ```
- **Wiring Native PC/Linux Unity 6 Clients:** set `ClientConfig.ServerUrl` (or pass `-serverUrl=wss://<service>.run.app/ws` on the command line).

---

## 8. Mobile Lighthouse & Browser DevTools Verification Checklist

After deploying to Cloud Run (or GCS+Cloud CDN), open your live `https://` URL in Chrome and verify:

1. **Network Tab (Brotli + Multi-Tier Caching):**
   - `Build/<hash>.wasm.br` → Status `200`, `Content-Type: application/wasm`, `Content-Encoding: br`, `Cache-Control: public, max-age=31536000, immutable`.
   - `sw.js` → Status `200`, `Cache-Control: no-cache, no-store, must-revalidate`, `Service-Worker-Allowed: /`.
   - `manifest.webmanifest` → Status `200`, `Content-Type: application/manifest+json; charset=utf-8`, `Cache-Control: no-cache, must-revalidate`.
   - Reload `index.html` → returns `304 Not Modified` (or instant Service Worker cache hit).
2. **Application Tab (PWA & Service Worker):**
   - **Manifest:** No errors; icons (`192x192`, `512x512`, maskable) render crisply; `display: fullscreen`.
   - **Service Workers:** `sw.js` is `activated and running`, with `/ws` and `/status` excluded from caching.
   - **Repeat Visit Speed:** Reload the page with `Disable cache` unchecked — `Build/*` loads instantaneously from Service Worker cache.
3. **Mobile Device & Lighthouse Audit:**
   - Open on Android Chrome (`Install App`) or iOS Safari (`Share → Add to Home Screen`) and verify fullscreen launch + responsive twin-stick touch controls.
   - Run Chrome DevTools → **Lighthouse** (Mobile, Progressive Web App + Best Practices) to confirm installability, HTTPS, viewport meta, and compressed transfer sizes.

---

## 9. Cost & Free-Tier Tips (University / Demo Usage)

Because `--min-instances=1 --no-cpu-throttling` keeps 2 vCPU / 1 GiB continuously allocated, pause Cloud Run when nobody is testing:

```bash
# Pause between playtests (zero idle compute charges)
gcloud run services update dying-horizon-server \
  --region=us-central1 --min-instances=0 --cpu-throttling

# Resume before playtest / presentation
gcloud run services update dying-horizon-server \
  --region=us-central1 --min-instances=1 --no-cpu-throttling

# Delete service completely after presentation
gcloud run services delete dying-horizon-server --region=us-central1
```

---

## 10. Live Logs & Prometheus Diagnostics

```bash
# Stream live Cloud Run server logs
gcloud run services logs tail dying-horizon-server --region=us-central1

# Inspect live JSON world telemetry & Prometheus metrics
curl -s https://<your-cloud-run-service>.run.app/status
curl -s https://<your-cloud-run-service>.run.app/metrics
```
