<#
.SYNOPSIS
    One-command GCP Cloud Run deployment for the Dying Horizon Dedicated Server.

.DESCRIPTION
    Validates gcloud CLI authentication, enables required Google Cloud APIs,
    ensures the Artifact Registry Docker repository exists, builds Server/Dockerfile
    remotely via Cloud Build (no local Docker daemon required), deploys the
    single-world authoritative server to Cloud Run, and prints live wss:// and
    https:// endpoints for Unity 6 clients.

.EXAMPLE
    .\Deploy\gcp\deploy-cloudrun.ps1 -ProjectId my-gcp-project

.EXAMPLE
    .\Deploy\gcp\deploy-cloudrun.ps1 -ProjectId my-gcp-project -Region southamerica-east1 -WorldSeed 2026 -MaxPlayers 100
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
    [switch]$SkipApiEnable
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Invoke-GCloud {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    & gcloud @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "gcloud command failed (exit code $LASTEXITCODE): gcloud $($Arguments -join ' ')"
    }
}

# 1. Resolve repository root and verify required files exist
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$dockerfilePath = Join-Path $repoRoot "Server\Dockerfile"
$cloudbuildPath = Join-Path $repoRoot "Deploy\gcp\cloudbuild.yaml"
$dockerignorePath = Join-Path $repoRoot ".dockerignore"

if (-not (Test-Path $dockerfilePath)) {
    throw "Required file not found: $dockerfilePath"
}
if (-not (Test-Path $cloudbuildPath)) {
    throw "Required file not found: $cloudbuildPath"
}

# 2. Verify gcloud CLI is installed
$gcloudCmd = Get-Command gcloud -ErrorAction SilentlyContinue
if ($null -eq $gcloudCmd) {
    Write-Error "Google Cloud CLI ('gcloud') was not found on PATH. Install it from https://cloud.google.com/sdk/docs/install and run 'gcloud auth login'."
    exit 1
}

# 3. Verify active authentication
$activeAccount = (& gcloud auth list --filter="status:ACTIVE" --format="value(account)" 2>$null | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($activeAccount)) {
    Write-Error "No active gcloud account found. Run 'gcloud auth login' first."
    exit 1
}

# 4. Resolve GCP Project ID
if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    $ProjectId = (& gcloud config get-value project 2>$null | Select-Object -First 1)
    if ($ProjectId -eq "(unset)") {
        $ProjectId = ""
    }
}
if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    Write-Error "No GCP Project ID specified. Pass -ProjectId <YOUR_PROJECT_ID> or run 'gcloud config set project <YOUR_PROJECT_ID>'."
    exit 1
}

$pvpValue = if ($PvpEnabled) { "true" } else { "false" }

Write-Host "=== Dying Horizon GCP Cloud Run Deployment ===" -ForegroundColor Cyan
Write-Host "Account      : $activeAccount"
Write-Host "Project      : $ProjectId"
Write-Host "Region       : $Region"
Write-Host "Service      : $ServiceName"
Write-Host "Artifact Repo: $RepoName"
Write-Host "World Config : Seed=$WorldSeed, Chunks=${ChunksX}x${ChunksY}, MaxPlayers=$MaxPlayers, TickRate=${TickRate}Hz, AOI=$AoiRadius, PvP=$pvpValue"
Write-Host ""

# 5. Enable required Google Cloud APIs
if (-not $SkipApiEnable) {
    Write-Host "[1/4] Enabling required GCP APIs (Cloud Run, Cloud Build, Artifact Registry)..." -ForegroundColor Yellow
    Invoke-GCloud -Arguments @(
        "services", "enable",
        "run.googleapis.com",
        "cloudbuild.googleapis.com",
        "artifactregistry.googleapis.com",
        "--project=$ProjectId"
    )
}
else {
    Write-Host "[1/4] Skipping API enablement (-SkipApiEnable specified)." -ForegroundColor DarkGray
}

# 6. Ensure Artifact Registry Docker repository exists
Write-Host "[2/4] Ensuring Artifact Registry repository '$RepoName' exists in '$Region'..." -ForegroundColor Yellow
& gcloud artifacts repositories describe $RepoName --location=$Region --project=$ProjectId *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Host "      Creating Artifact Registry repository '$RepoName'..."
    Invoke-GCloud -Arguments @(
        "artifacts", "repositories", "create", $RepoName,
        "--repository-format=docker",
        "--location=$Region",
        "--description=Dying Horizon dedicated server container images",
        "--project=$ProjectId"
    )
}
else {
    Write-Host "      Repository '$RepoName' already exists."
}

# 7. Submit remote build & Cloud Run deployment from repository root
Write-Host "[3/4] Submitting Cloud Build & deploying to Cloud Run..." -ForegroundColor Yellow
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
    "_PVP_ENABLED=$pvpValue"
) -join ","

$buildArgs = @(
    "builds", "submit",
    "--project=$ProjectId",
    "--config=Deploy/gcp/cloudbuild.yaml",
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

# 8. Query live Cloud Run service URL and print endpoints
Write-Host "[4/4] Retrieving live Cloud Run service URL..." -ForegroundColor Yellow
$serviceUrl = (& gcloud run services describe $ServiceName --region=$Region --project=$ProjectId --format="value(status.url)" | Select-Object -First 1)
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($serviceUrl)) {
    throw "Deployment succeeded, but failed to retrieve Cloud Run service URL for '$ServiceName'."
}

$serviceUrl = $serviceUrl.TrimEnd("/")
$wsUrl = ($serviceUrl -replace "^https://", "wss://") + "/ws"

Write-Host ""
Write-Host "=== Deployment Complete ===" -ForegroundColor Green
Write-Host "Unity WebSocket URL : $wsUrl"
Write-Host "Status Endpoint     : $serviceUrl/status"
Write-Host "Health Endpoint     : $serviceUrl/healthz"
Write-Host "Ready Endpoint      : $serviceUrl/readyz"
Write-Host "Metrics Endpoint    : $serviceUrl/metrics"
Write-Host ""
Write-Host "Unity ClientConfig  : Set ServerUrl = $wsUrl"
Write-Host "Unity CLI override  : -serverUrl=$wsUrl"
