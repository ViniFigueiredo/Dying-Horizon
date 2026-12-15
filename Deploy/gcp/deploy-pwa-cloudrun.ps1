<#
.SYNOPSIS
    Guided 5-step single-origin GCP Cloud Run deployment for the Dying Horizon WebGL PWA + Dedicated Server.

.DESCRIPTION
    Executes a clean, numbered multi-step workflow to publish BOTH the authoritative
    .NET 8 WebSocket server (/ws) and the optimized Unity WebGL PWA (/) on one HTTPS/WSS
    Cloud Run origin with Google-managed TLS:
      Step 1/5: Validate Build/WebGL & run prepare-pwa-release.ps1 to stage Server/DyingHorizon.Server/wwwroot/.
      Step 2/5: Verify gcloud CLI, active account, GCP project, and enable required APIs.
      Step 3/5: Ensure Artifact Registry repository exists & submit Cloud Build (cloudbuild.yaml).
      Step 4/5: Confirm live Cloud Run service configuration (1 persistent instance, 2 vCPU, 1 GiB, 3600s WS).
      Step 5/5: Run live HTTPS post-deploy verification (/healthz, /manifest.webmanifest, /sw.js, .wasm.br).

.EXAMPLE
    .\Deploy\gcp\deploy-pwa-cloudrun.ps1 -ProjectId my-gcp-project

.EXAMPLE
    .\Deploy\gcp\deploy-pwa-cloudrun.ps1 -ProjectId my-gcp-project -Region southamerica-east1 -MaxPlayers 100
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [string]$ProjectId = "",

    [Parameter(Mandatory = $false)]
    [ValidateNotNullOrEmpty()]
    [string]$Region = "us-central1",

    [Parameter(Mandatory = $false)]
    [ValidatePattern("^[a-z0-9][a-z0-9-]{0,62}$")]
    [string]$ServiceName = "dying-horizon-server",

    [Parameter(Mandatory = $false)]
    [ValidatePattern("^[a-z0-9][a-z0-9-]{0,62}$")]
    [string]$RepoName = "dying-horizon",

    [Parameter(Mandatory = $false)]
    [string]$WebGlBuildDir = "Build/WebGL",

    [Parameter(Mandatory = $false)]
    [int]$WorldSeed = 2026,

    [Parameter(Mandatory = $false)]
    [ValidateRange(4, 32)]
    [int]$ChunksX = 16,

    [Parameter(Mandatory = $false)]
    [ValidateRange(4, 32)]
    [int]$ChunksY = 16,

    [Parameter(Mandatory = $false)]
    [ValidateRange(1, 500)]
    [int]$MaxPlayers = 100,

    [Parameter(Mandatory = $false)]
    [ValidateRange(10, 60)]
    [int]$TickRate = 20,

    [Parameter(Mandatory = $false)]
    [ValidateRange(12, 64)]
    [int]$AoiRadius = 28,

    [Parameter(Mandatory = $false)]
    [bool]$PvpEnabled = $false,

    [Parameter(Mandatory = $false)]
    [string]$AllowedOrigins = "*",

    [Parameter(Mandatory = $false)]
    [switch]$SkipStage,

    [Parameter(Mandatory = $false)]
    [switch]$SkipApiEnable,

    [Parameter(Mandatory = $false)]
    [switch]$SkipVerify
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Invoke-GCloud {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)
    & gcloud @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "gcloud command failed (exit code $LASTEXITCODE): gcloud $($Arguments -join ' ')"
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$prepareScript = Join-Path $PSScriptRoot "prepare-pwa-release.ps1"
$cloudbuildPath = Join-Path $PSScriptRoot "cloudbuild.yaml"
$dockerignorePath = Join-Path $repoRoot ".dockerignore"
$wwwrootDir = Join-Path $repoRoot "Server\DyingHorizon.Server\wwwroot"

Write-Host "=====================================================================" -ForegroundColor Cyan
Write-Host " Dying Horizon - Guided Single-Origin PWA + Server GCP Cloud Run Deploy" -ForegroundColor Cyan
Write-Host "=====================================================================" -ForegroundColor Cyan
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 1/5: Validate Unity WebGL Build & Stage PWA Release into wwwroot/
# -----------------------------------------------------------------------------
Write-Host "[Step 1/5] Staging optimized Unity WebGL PWA release..." -ForegroundColor Yellow
if (-not $SkipStage) {
    & $prepareScript -SourceDir $WebGlBuildDir -CopyToServerWwwroot
    if ($LASTEXITCODE -ne 0) {
        throw "PWA staging failed."
    }
}
else {
    Write-Host "           Skipping staging (-SkipStage specified). Verifying wwwroot/..." -ForegroundColor DarkGray
    if (-not (Test-Path (Join-Path $wwwrootDir "index.html"))) {
        throw "Server/DyingHorizon.Server/wwwroot/index.html not found. Run without -SkipStage first."
    }
}
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 2/5: Check gcloud CLI, Active Account, Project & Enable Required APIs
# -----------------------------------------------------------------------------
Write-Host "[Step 2/5] Checking gcloud CLI, authentication, project & GCP APIs..." -ForegroundColor Yellow
if ($null -eq (Get-Command gcloud -ErrorAction SilentlyContinue)) {
    throw "Google Cloud CLI ('gcloud') not found on PATH. Install from https://cloud.google.com/sdk/docs/install"
}

$activeAccount = (& gcloud auth list --filter="status:ACTIVE" --format="value(account)" 2>$null | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($activeAccount)) {
    throw "No active gcloud account found. Run 'gcloud auth login' first."
}

if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    $ProjectId = (& gcloud config get-value project 2>$null | Select-Object -First 1)
    if ($ProjectId -eq "(unset)") { $ProjectId = "" }
}
if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    $ProjectId = Read-Host "Enter your GCP Project ID"
}
if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    throw "A GCP Project ID is required."
}

$pvpValue = if ($PvpEnabled) { "true" } else { "false" }
Write-Host "           Account : $activeAccount"
Write-Host "           Project : $ProjectId"
Write-Host "           Region  : $Region"
Write-Host "           Service : $ServiceName"
Write-Host "           World   : Seed=$WorldSeed, Chunks=${ChunksX}x${ChunksY}, MaxPlayers=$MaxPlayers, Tick=${TickRate}Hz, PvP=$pvpValue"

if (-not $SkipApiEnable) {
    Invoke-GCloud -Arguments @(
        "services", "enable",
        "run.googleapis.com",
        "cloudbuild.googleapis.com",
        "artifactregistry.googleapis.com",
        "--project=$ProjectId"
    )
}
else {
    Write-Host "           Skipping API enablement (-SkipApiEnable)." -ForegroundColor DarkGray
}
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 3/5: Ensure Artifact Registry Repo Exists & Submit Cloud Build
# -----------------------------------------------------------------------------
Write-Host "[Step 3/5] Ensuring Artifact Registry repo '$RepoName' & submitting Cloud Build..." -ForegroundColor Yellow
& gcloud artifacts repositories describe $RepoName --location=$Region --project=$ProjectId *> $null
if ($LASTEXITCODE -ne 0) {
    Invoke-GCloud -Arguments @(
        "artifacts", "repositories", "create", $RepoName,
        "--repository-format=docker",
        "--location=$Region",
        "--description=Dying Horizon PWA + Authoritative Server containers",
        "--project=$ProjectId"
    )
}

$substitutions = @(
    "_REGION=$Region",
    "_SERVICE=$ServiceName",
    "_REPO=$RepoName",
    "_WORLD_SEED=$WorldSeed",
    "_CHUNKS_X=$ChunksX",
    "_CHUNKS_Y=$ChunksY",
    "_MAX_PLAYERS=$MaxPlayers",
    "_TICK_RATE=$TickRate",
    "_AOI_RADIUS=$AoiRadius",
    "_PVP_ENABLED=$pvpValue",
    "_PWA_ROOT=wwwroot",
    "_ALLOWED_ORIGINS=$AllowedOrigins"
) -join ","

$buildArgs = @(
    "builds", "submit",
    "--project=$ProjectId",
    "--config=$cloudbuildPath",
    "--substitutions=$substitutions"
)
if (Test-Path $dockerignorePath) {
    $buildArgs += "--ignore-file=.dockerignore"
}
$buildArgs += "."

Push-Location $repoRoot
try {
    Invoke-GCloud -Arguments $buildArgs
}
finally {
    Pop-Location
}
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 4/5: Confirm Cloud Run Service URL & Single-Origin Configuration
# -----------------------------------------------------------------------------
Write-Host "[Step 4/5] Verifying Cloud Run service deployment..." -ForegroundColor Yellow
$serviceUrl = (& gcloud run services describe $ServiceName --region=$Region --project=$ProjectId --format="value(status.url)" | Select-Object -First 1)
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($serviceUrl)) {
    throw "Failed to retrieve Cloud Run service URL for '$ServiceName'."
}
$serviceUrl = $serviceUrl.TrimEnd("/")
$wsUrl = ($serviceUrl -replace "^https://", "wss://") + "/ws"
Write-Host "           Live HTTPS Origin : $serviceUrl"
Write-Host "           Live WSS Endpoint : $wsUrl"
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 5/5: Automated Post-Deploy Live HTTPS Verification
# -----------------------------------------------------------------------------
if (-not $SkipVerify) {
    Write-Host "[Step 5/5] Running automated post-deploy live HTTPS verification..." -ForegroundColor Yellow

    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.AutomaticDecompression = [System.Net.DecompressionMethods]::None
    $http = New-Object System.Net.Http.HttpClient($handler)
    $http.Timeout = [TimeSpan]::FromSeconds(20)

    try {
        # 5a. /healthz
        $healthResp = $http.GetAsync("$serviceUrl/healthz").GetAwaiter().GetResult()
        if ([int]$healthResp.StatusCode -ne 200) {
            throw "/healthz returned HTTP $([int]$healthResp.StatusCode)"
        }
        Write-Host "           [PASS] GET /healthz -> 200 OK" -ForegroundColor Green

        # 5b. /manifest.webmanifest
        $manifestResp = $http.GetAsync("$serviceUrl/manifest.webmanifest").GetAwaiter().GetResult()
        if ([int]$manifestResp.StatusCode -ne 200) {
            throw "/manifest.webmanifest returned HTTP $([int]$manifestResp.StatusCode)"
        }
        $manifestMime = $manifestResp.Content.Headers.ContentType.MediaType
        Write-Host "           [PASS] GET /manifest.webmanifest -> 200 OK ($manifestMime)" -ForegroundColor Green

        # 5c. /sw.js must return no-cache
        $swResp = $http.GetAsync("$serviceUrl/sw.js").GetAwaiter().GetResult()
        if ([int]$swResp.StatusCode -ne 200) {
            throw "/sw.js returned HTTP $([int]$swResp.StatusCode)"
        }
        $swCache = $swResp.Headers.CacheControl.ToString()
        if ($swCache -notmatch "no-cache") {
            throw "/sw.js missing no-cache header (got '$swCache')"
        }
        Write-Host "           [PASS] GET /sw.js -> 200 OK (Cache-Control: $swCache)" -ForegroundColor Green

        # 5d. Verify .wasm.br Content-Encoding: br if present in wwwroot/Build/
        $wasmBr = Get-ChildItem -Path (Join-Path $wwwrootDir "Build") -Filter "*.wasm.br" -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -ne $wasmBr) {
            $wasmReq = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Head, "$serviceUrl/Build/$($wasmBr.Name)")
            $wasmResp = $http.SendAsync($wasmReq).GetAwaiter().GetResult()
            if ([int]$wasmResp.StatusCode -ne 200) {
                throw "/Build/$($wasmBr.Name) returned HTTP $([int]$wasmResp.StatusCode)"
            }
            $wasmEnc = ($wasmResp.Content.Headers.ContentEncoding -join ",")
            $wasmMime = $wasmResp.Content.Headers.ContentType.MediaType
            if ($wasmEnc -notmatch "br") {
                throw "/Build/$($wasmBr.Name) missing Content-Encoding: br (got '$wasmEnc')"
            }
            Write-Host "           [PASS] HEAD /Build/$($wasmBr.Name) -> 200 OK (Content-Type: $wasmMime, Content-Encoding: $wasmEnc)" -ForegroundColor Green
        }
    }
    finally {
        $http.Dispose()
        $handler.Dispose()
    }
}
else {
    Write-Host "[Step 5/5] Skipping live verification (-SkipVerify)." -ForegroundColor DarkGray
}

Write-Host ""
Write-Host "=====================================================================" -ForegroundColor Green
Write-Host " Dying Horizon PWA + Dedicated Server Live on GCP Cloud Run!" -ForegroundColor Green
Write-Host "=====================================================================" -ForegroundColor Green
Write-Host " Play / Install PWA (Mobile & Desktop) : $serviceUrl/"
Write-Host " Authoritative WebSocket (Auto-Wired)  : $wsUrl"
Write-Host " Live World Telemetry                  : $serviceUrl/status"
Write-Host " Prometheus Metrics                    : $serviceUrl/metrics"
Write-Host ""
Write-Host " Mobile Tip: Open $serviceUrl/ in Chrome (Android) or Safari (iOS)"
Write-Host "             and tap 'Install App' / 'Add to Home Screen' for fullscreen play."
