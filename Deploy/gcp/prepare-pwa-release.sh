#!/usr/bin/env bash
# Dying Horizon â€” PWA Release Packager (Bash)
# Usage:
#   ./Deploy/gcp/prepare-pwa-release.sh --copy-to-wwwroot
#   ./Deploy/gcp/prepare-pwa-release.sh --source Build/WebGL --output Build/WebGL-Release --server-url wss://example.run.app/ws

set -euo pipefail

SOURCE_DIR="Build/WebGL"
OUTPUT_DIR="Build/WebGL-Release"
COPY_TO_WWWROOT=false
SERVER_URL=""
SKIP_COMPRESSION=false

usage() {
  cat <<'EOF'
Usage: prepare-pwa-release.sh [OPTIONS]

Options:
  --source DIR         Unity WebGL build folder (default: Build/WebGL)
  --output DIR         Staged PWA release folder (default: Build/WebGL-Release)
  --copy-to-wwwroot    Copy staged release into Server/DyingHorizon.Server/wwwroot/
  --server-url URL     Inject window.DH_CONFIG.serverUrl into config.js (for split CDN)
  --skip-compression   Skip pre-compressing app-shell text assets (.br/.gz)
  -h, --help           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --source) SOURCE_DIR="$2"; shift 2 ;;
    --output) OUTPUT_DIR="$2"; shift 2 ;;
    --copy-to-wwwroot) COPY_TO_WWWROOT=true; shift ;;
    --server-url) SERVER_URL="$2"; shift 2 ;;
    --skip-compression) SKIP_COMPRESSION=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Error: unknown argument '$1'" >&2; usage; exit 1 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

resolve_path() {
  local p="$1"
  if [[ "$p" = /* ]]; then
    echo "$p"
  else
    echo "${REPO_ROOT}/${p}"
  fi
}

RESOLVED_SOURCE="$(resolve_path "${SOURCE_DIR}")"
RESOLVED_OUTPUT="$(resolve_path "${OUTPUT_DIR}")"
WWWROOT_DIR="${REPO_ROOT}/Server/DyingHorizon.Server/wwwroot"

if [[ ! -d "${RESOLVED_SOURCE}" ]]; then
  echo "Error: Unity WebGL build directory not found: ${RESOLVED_SOURCE}" >&2
  echo "Build it first in Unity 6 via: DyingHorizon -> WebGL -> Build Optimized PWA" >&2
  exit 1
fi
if [[ ! -f "${RESOLVED_SOURCE}/index.html" || ! -d "${RESOLVED_SOURCE}/Build" ]]; then
  echo "Error: '${RESOLVED_SOURCE}' must contain index.html and Build/." >&2
  exit 1
fi

PYTHON_BIN=""
if command -v python3 >/dev/null 2>&1; then
  PYTHON_BIN="python3"
elif command -v python >/dev/null 2>&1; then
  PYTHON_BIN="python"
else
  echo "Error: python3 (or python) is required for deterministic SHA-256 stamping and size reporting." >&2
  exit 1
fi

echo "=== Dying Horizon PWA Release Packager ==="
echo "Source : ${RESOLVED_SOURCE}"
echo "Output : ${RESOLVED_OUTPUT}"
echo ""

# 1. Stage clean output directory
rm -rf "${RESOLVED_OUTPUT}"
mkdir -p "${RESOLVED_OUTPUT}"
cp -R "${RESOLVED_SOURCE}/." "${RESOLVED_OUTPUT}/"

# 2. Compute deterministic SHA-256 over Build/*, stamp sw.js, optionally write config.js
CACHE_VERSION="$("${PYTHON_BIN}" - "${RESOLVED_OUTPUT}" "${SERVER_URL}" <<'PY'
import hashlib, json, os, re, sys

out_dir = sys.argv[1]
server_url = sys.argv[2]
build_dir = os.path.join(out_dir, "Build")

build_files = []
for root, _, files in os.walk(build_dir):
    for f in files:
        full = os.path.join(root, f)
        rel = os.path.relpath(full, build_dir).replace("\\", "/")
        build_files.append((rel, full))
build_files.sort(key=lambda x: x[0])

if not build_files:
    sys.stderr.write(f"Error: No files found inside '{build_dir}'.\n")
    sys.exit(1)

h = hashlib.sha256()
precache_urls = []
for rel, full in build_files:
    h.update((rel + "\n").encode("utf-8"))
    with open(full, "rb") as fin:
        while True:
            chunk = fin.read(65536)
            if not chunk:
                break
            h.update(chunk)
    if not re.search(r"\.symbols\.json(\.br|\.gz)?$", rel, re.IGNORECASE):
        precache_urls.append(f"./Build/{rel}")

cache_version = f"dh-pwa-{h.hexdigest()[:8]}"
sys.stderr.write(f"[1/4] Computed Build/ SHA-256 fingerprint: {cache_version} ({len(build_files)} build artifacts)\n")

sw_path = os.path.join(out_dir, "sw.js")
if os.path.isfile(sw_path):
    with open(sw_path, "r", encoding="utf-8") as fin:
        sw = fin.read()
    sw = sw.replace("__DH_CACHE_VERSION__", cache_version)
    sw = re.sub(
        r'(const\s+CACHE_VERSION\s*=\s*)["\'][^"\']*["\'](\s*;)',
        rf'\1"{cache_version}"\2',
        sw,
    )
    urls_json = json.dumps(precache_urls)
    injected = False
    for token in ("__DH_BUILD_PRECACHE_URLS__", "__DH_PRECACHE_BUILD_FILES__"):
        if token in sw:
            sw = sw.replace(token, urls_json)
            injected = True
    if not injected:
        pattern = r'(const\s+(?:BUILD_PRECACHE_URLS|PRECACHE_BUILD_FILES|UNITY_BUILD_ASSETS)\s*=\s*)\[[\s\S]*?\](\s*;)'
        if re.search(pattern, sw):
            sw = re.sub(pattern, rf'\1{urls_json}\2', sw)
            injected = True
    if not injected:
        sw = f"const BUILD_PRECACHE_URLS = {urls_json};\n" + sw
    with open(sw_path, "w", encoding="utf-8", newline="\n") as fout:
        fout.write(sw)
    sys.stderr.write(f"      Stamped sw.js -> CACHE_VERSION={cache_version}, precache count={len(precache_urls)}\n")
else:
    sys.stderr.write(f"      Warning: sw.js not found in {out_dir} (skipping Service Worker stamp).\n")

if server_url:
    config_js = (
        "// Auto-generated by Dying Horizon PWA Release Packager\n"
        "window.DH_CONFIG = Object.assign({}, window.DH_CONFIG || {}, {\n"
        f"  serverUrl: {json.dumps(server_url)}\n"
        "});\n"
    )
    with open(os.path.join(out_dir, "config.js"), "w", encoding="utf-8", newline="\n") as fout:
        fout.write(config_js)
    index_path = os.path.join(out_dir, "index.html")
    with open(index_path, "r", encoding="utf-8") as fin:
        html = fin.read()
    if not re.search(r'src\s*=\s*["\']\.?/?config\.js["\']', html, re.IGNORECASE):
        html = re.sub(r'</head>', '  <script src="config.js"></script>\n</head>', html, count=1, flags=re.IGNORECASE)
        with open(index_path, "w", encoding="utf-8", newline="\n") as fout:
            fout.write(html)
    sys.stderr.write(f"      Injected config.js -> serverUrl={server_url}\n")

print(cache_version)
PY
)"

# 3. Pre-compress app-shell text assets (.br via brotli/uv if available + .gz)
if [[ "${SKIP_COMPRESSION}" == "false" ]]; then
  echo "[2/4] Pre-compressing app-shell text assets..."
  SHELL_FILES=()
  for name in index.html manifest.webmanifest pwa.css pwa.js config.js; do
    if [[ -f "${RESOLVED_OUTPUT}/${name}" ]]; then
      SHELL_FILES+=("${RESOLVED_OUTPUT}/${name}")
    fi
  done
  while IFS= read -r -d '' loader; do
    SHELL_FILES+=("${loader}")
  done < <(find "${RESOLVED_OUTPUT}/Build" -maxdepth 1 -type f -name '*.loader.js' -print0 2>/dev/null || true)

  BR_STATUS="unavailable (using .gz fallback)"
  if [[ ${#SHELL_FILES[@]} -gt 0 ]]; then
    if command -v brotli >/dev/null 2>&1; then
      for f in "${SHELL_FILES[@]}"; do
        brotli -f -q 11 -o "${f}.br" "${f}"
        if [[ $(wc -c < "${f}.br") -ge $(wc -c < "${f}") ]]; then
          rm -f "${f}.br"
        fi
      done
      BR_STATUS="enabled (brotli CLI)"
    elif "${PYTHON_BIN}" -c "import brotli" >/dev/null 2>&1; then
      "${PYTHON_BIN}" - "${SHELL_FILES[@]}" <<'PY'
import sys, brotli
for path in sys.argv[1:]:
    with open(path, "rb") as fin:
        raw = fin.read()
    comp = brotli.compress(raw, quality=11)
    if len(comp) < len(raw):
        with open(path + ".br", "wb") as fout:
            fout.write(comp)
PY
      BR_STATUS="enabled (python brotli)"
    elif command -v uv >/dev/null 2>&1; then
      if uv run --quiet --with brotli python - "${SHELL_FILES[@]}" <<'PY' 2>/dev/null
import sys, brotli
for path in sys.argv[1:]:
    with open(path, "rb") as fin:
        raw = fin.read()
    comp = brotli.compress(raw, quality=11)
    if len(comp) < len(raw):
        with open(path + ".br", "wb") as fout:
            fout.write(comp)
PY
      then
        BR_STATUS="enabled (uv brotli)"
      fi
    fi

    GZ_COUNT="$("${PYTHON_BIN}" - "${SHELL_FILES[@]}" <<'PY'
import gzip, sys
count = 0
for path in sys.argv[1:]:
    with open(path, "rb") as fin:
        raw = fin.read()
    comp = gzip.compress(raw, compresslevel=9)
    if len(comp) < len(raw):
        with open(path + ".gz", "wb") as fout:
            fout.write(comp)
        count += 1
print(count)
PY
)"
    echo "      Brotli (.br): ${BR_STATUS} | Gzip (.gz): ${GZ_COUNT} files compressed"
  fi
else
  echo "[2/4] Skipping app-shell pre-compression (--skip-compression)."
fi

# 4. Optionally copy staged release into Server/DyingHorizon.Server/wwwroot/
if [[ "${COPY_TO_WWWROOT}" == "true" ]]; then
  echo "[3/4] Copying staged PWA release into Server/DyingHorizon.Server/wwwroot/..."
  mkdir -p "${WWWROOT_DIR}"
  find "${WWWROOT_DIR}" -mindepth 1 -maxdepth 1 ! -name '.gitkeep' -exec rm -rf {} +
  cp -R "${RESOLVED_OUTPUT}/." "${WWWROOT_DIR}/"
  echo "      Staged into ${WWWROOT_DIR}"
else
  echo "[3/4] Skipping wwwroot copy (pass --copy-to-wwwroot to stage for single-origin server)."
fi

# 5. Mobile Bundle Size Report
echo "[4/4] Mobile Bundle Size Report:"
"${PYTHON_BIN}" - "${RESOLVED_OUTPUT}" "${CACHE_VERSION}" <<'PY'
import os, re, sys

out_dir, cache_version = sys.argv[1], sys.argv[2]

def fmt(b):
    return f"{b / 1048576.0:.2f} MB" if b >= 1048576 else f"{b / 1024.0:.1f} KB"

all_files = []
for root, _, files in os.walk(out_dir):
    for f in files:
        full = os.path.join(root, f)
        rel = os.path.relpath(full, out_dir).replace("\\", "/")
        all_files.append((rel, full))
all_files.sort(key=lambda x: x[0])

print("")
print(f"  {'Asset (Wire Payload)':<48} {'Size':>12}  Encoding")
print("  " + "-" * 74)

total_wire = 0
for rel, full in all_files:
    if re.search(r"\.symbols\.json(\.br|\.gz)?$", rel, re.IGNORECASE):
        continue
    if (rel.endswith(".br") or rel.endswith(".gz")) and os.path.isfile(full[:-3]):
        continue
    wire = os.path.getsize(full)
    enc = "identity"
    if rel.endswith(".br"):
        enc = "br (native)"
    elif rel.endswith(".gz"):
        enc = "gzip (native)"
    elif os.path.isfile(full + ".br"):
        wire = os.path.getsize(full + ".br")
        enc = "br (sidecar)"
    elif os.path.isfile(full + ".gz"):
        wire = os.path.getsize(full + ".gz")
        enc = "gzip (sidecar)"
    total_wire += wire
    print(f"  {rel:<48} {fmt(wire):>12}  {enc}")

print("  " + "-" * 74)
total_mb = total_wire / 1048576.0
print(f"  TOTAL COLD MOBILE DOWNLOAD : {fmt(total_wire)} ({total_wire:,} bytes)")
print(
    f"  Est. Cold Load Time        : 4G (10 Mbps) ~{total_wire / 1250000.0:.1f}s"
    f" | Fast 4G (25 Mbps) ~{total_wire / 3125000.0:.1f}s"
    f" | 5G/Wi-Fi ~{total_wire / 12500000.0:.1f}s"
)
print(f"  Est. Repeat Visit (SW)     : < 0.5s (cached in Service Worker '{cache_version}')")
print("")
if total_wire > 15728640:
    print(f"  [WARNING] Total mobile bundle size ({total_mb:.2f} MB) exceeds the 15.00 MB budget!")
    print("            Check Brotli compression, ManagedStrippingLevel.High, DiskSizeLTO, shader stripping, and texture sizes.")
else:
    print(f"  [OK] Mobile bundle size ({total_mb:.2f} MB) is within the 15.00 MB target budget.")
PY
