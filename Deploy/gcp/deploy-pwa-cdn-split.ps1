<#
.SYNOPSIS
    Guided 5-step Tier-2 Split GCP deployment: Static WebGL PWA on Google Cloud Storage + Cloud CDN,
    connected via wss:// to the authoritative Dying Horizon server on Cloud Run.

.DESCRIPTION
    Executes a numbered 5-step workflow for global edge-cached PWA delivery:
      Step 1/5: Fetch (or deploy) the Cloud Run authoritative server wss:// URL.
      Step 2/5: Stage PWA release injecting window.DH_CONFIG = { serverUrl: "wss://..." } into config.js.
      Step 3/5: Create/configure GCS bucket with website config, public read IAM, and CORS policy.
      Step 4/5: Upload PWA assets in strict header tiers (immutable .br bundles, SWR shell, no-cache index/manifest, no-store sw.js).
      Step 5/5: Print exact Cloud CDN External HTTPS Load Balancer + custom domain attachment commands.

.EXAMPLE
    .\Deploy\gcp\deploy-pwa-cdn-split.ps1 -ProjectId my-gcp-project -BucketName dying-horizon-pwa-prod

.EXAMPLE
    .\Deploy\gcp\deploy-pwa-cdn-split.ps1 -ProjectId my-gcp-project -BucketName my-dh-pwa -DeployServerFirst -Region southamerica-east1
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [string]$ProjectId = "",

    [Parameter(Mandatory = $true)]
    [ValidatePattern("^[a-z0-9][a-z0-9._-]{1,61}[a-z0-9]$")]
    [string]$BucketName,

    [Parameter(Mandatory = $false)]
    [string]$BucketLocation = "US",

    [Parameter(Mandatory = $false)]
    [string]$Region = "us-central1",

    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "dying-horizon-server",

    [Parameter(Mandatory = $false)]
    [string]$ServerWsUrl = "",

    [Parameter(Mandatory = $false)]
    [string]$WebGlBuildDir = "Build/WebGL",

    [Parameter(Mandatory = $false)]
    [switch]$DeployServerFirst,

    [Parameter(Mandatory = $false)]
    [switch]$SkipApiEnable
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

function Get-MimeType {
    param([string]$FileName)
    $inner = $FileName
    if ($inner.EndsWith(".br", [System.StringComparison]::OrdinalIgnoreCase) -or
        $inner.EndsWith(".gz", [System.StringComparison]::OrdinalIgnoreCase)) {
        $inner = $inner.Substring(0, $inner.Length - 3)
    }

    switch -Regex ($inner.ToLowerInvariant()) {
        "\.wasm$"         { return "application/wasm" }
        "\.m?js$"         { return "application/javascript; charset=utf-8" }
        "\.data$"         { return "application/octet-stream" }
        "\.webmanifest$"  { return "application/manifest+json; charset=utf-8" }
        "\.json$"         { return "application/json; charset=utf-8" }
        "\.html?$"        { return "text/html; charset=utf-8" }
        "\.css$"          { return "text/css; charset=utf-8" }
        "\.png$"          { return "image/png" }
        "\.jpe?g$"        { return "image/jpeg" }
        "\.webp$"         { return "image/webp" }
        "\.svg$"          { return "image/svg+xml" }
        "\.ico$"          { return "image/x-icon" }
        default           { return "application/octet-stream" }
    }
}

function Test-IsHashedFilename {
    param([string]$FileName)
    return ($FileName -imatch "(?:^[0-9a-f]{8,}\.|[._-][0-9a-f]{8,}\.)")
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$prepareScript = Join-Path $PSScriptRoot "prepare-pwa-release.ps1"
$serverDeployScript = Join-Path $PSScriptRoot "deploy-cloudrun.ps1"
$releaseDir = Join-Path $repoRoot "Build\WebGL-Release-CDN"

if ($null -eq (Get-Command gcloud -ErrorAction SilentlyContinue)) {
    throw "Google Cloud CLI ('gcloud') not found on PATH."
}
if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    $ProjectId = (& gcloud config get-value project 2>$null | Select-Object -First 1)
    if ($ProjectId -eq "(unset)") { $ProjectId = "" }
}
if ([string]::IsNullOrWhiteSpace($ProjectId)) {
    throw "GCP Project ID is required. Pass -ProjectId <ID> or run 'gcloud config set project <ID>'."
}

Write-Host "=====================================================================" -ForegroundColor Cyan
Write-Host " Dying Horizon - Tier-2 Split GCS + Cloud CDN & Cloud Run Deploy" -ForegroundColor Cyan
Write-Host "=====================================================================" -ForegroundColor Cyan
Write-Host "Project : $ProjectId"
Write-Host "Bucket  : gs://$BucketName ($BucketLocation)"
Write-Host "Server  : $ServiceName ($Region)"
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 1/5: Deploy or Fetch Cloud Run Game Server WebSocket URL (wss://.../ws)
# -----------------------------------------------------------------------------
Write-Host "[Step 1/5] Resolving authoritative Cloud Run game server wss:// URL..." -ForegroundColor Yellow
if ($DeployServerFirst) {
    & $serverDeployScript -ProjectId $ProjectId -Region $Region -ServiceName $ServiceName
    if ($LASTEXITCODE -ne 0) { throw "Cloud Run server deployment failed." }
}

if ([string]::IsNullOrWhiteSpace($ServerWsUrl)) {
    $serviceUrl = (& gcloud run services describe $ServiceName --region=$Region --project=$ProjectId --format="value(status.url)" 2>$null | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($serviceUrl)) {
        throw "Could not find Cloud Run service '$ServiceName' in '$Region'. Pass -DeployServerFirst or -ServerWsUrl wss://<host>/ws."
    }
    $serviceUrl = $serviceUrl.TrimEnd("/")
    $ServerWsUrl = ($serviceUrl -replace "^https://", "wss://") + "/ws"
}
Write-Host "           Game Server WSS : $ServerWsUrl"
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 2/5: Stage PWA Release with config.js pointing to wss:// Cloud Run
# -----------------------------------------------------------------------------
Write-Host "[Step 2/5] Staging PWA release with config.js -> $ServerWsUrl ..." -ForegroundColor Yellow
& $prepareScript -SourceDir $WebGlBuildDir -OutputDir $releaseDir -ServerUrl $ServerWsUrl -SkipCompression
if ($LASTEXITCODE -ne 0) { throw "PWA staging failed." }
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 3/5: Create/Configure GCS Bucket (Website, Public Read, CORS)
# -----------------------------------------------------------------------------
Write-Host "[Step 3/5] Configuring GCS bucket gs://$BucketName ..." -ForegroundColor Yellow
if (-not $SkipApiEnable) {
    Invoke-GCloud -Arguments @("services", "enable", "storage.googleapis.com", "compute.googleapis.com", "--project=$ProjectId")
}

& gcloud storage buckets describe "gs://$BucketName" --project=$ProjectId *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Host "           Creating bucket gs://$BucketName in $BucketLocation..."
    Invoke-GCloud -Arguments @(
        "storage", "buckets", "create", "gs://$BucketName",
        "--project=$ProjectId",
        "--location=$BucketLocation",
        "--uniform-bucket-level-access"
    )
}

Invoke-GCloud -Arguments @(
    "storage", "buckets", "update", "gs://$BucketName",
    "--web-main-page-suffix=index.html",
    "--web-error-page=index.html"
)

Invoke-GCloud -Arguments @(
    "storage", "buckets", "add-iam-policy-binding", "gs://$BucketName",
    "--member=allUsers",
    "--role=roles/storage.objectViewer"
)

$corsFile = Join-Path ([System.IO.Path]::GetTempPath()) "dh-gcs-cors-$([Guid]::NewGuid().ToString('N')).json"
try {
    @'
[
  {
    "origin": ["*"],
    "method": ["GET", "HEAD", "OPTIONS"],
    "responseHeader": ["Content-Type", "Content-Encoding", "Cache-Control", "ETag"],
    "maxAgeSeconds": 3600
  }
]
'@ | Set-Content -Path $corsFile -Encoding UTF8
    Invoke-GCloud -Arguments @("storage", "buckets", "update", "gs://$BucketName", "--cors-file=$corsFile")
}
finally {
    if (Test-Path $corsFile) { Remove-Item $corsFile -Force }
}
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 4/5: Upload Assets in Strict Cache-Control & Content-Encoding Tiers
# -----------------------------------------------------------------------------
Write-Host "[Step 4/5] Uploading PWA assets in strict header tiers to gs://$BucketName ..." -ForegroundColor Yellow

$allFiles = @(Get-ChildItem -Path $releaseDir -File -Recurse)
$swFile = $null

foreach ($file in $allFiles) {
    $rel = $file.FullName.Substring($releaseDir.Length).TrimStart("\", "/").Replace("\", "/")
    if ($rel -ieq "sw.js") {
        $swFile = $file
        continue
    }

    $name = $file.Name
    $mime = Get-MimeType -FileName $name
    $encoding = ""
    if ($name.EndsWith(".br", [System.StringComparison]::OrdinalIgnoreCase)) { $encoding = "br" }
    elseif ($name.EndsWith(".gz", [System.StringComparison]::OrdinalIgnoreCase)) { $encoding = "gzip" }

    if (Test-IsHashedFilename -FileName $name) {
        $cacheControl = "public, max-age=31536000, immutable"
    }
    elseif ($name -ieq "index.html" -or $name -ieq "manifest.webmanifest" -or $name -ieq "config.js" -or $name -imatch "\.json$") {
        $cacheControl = "no-cache, must-revalidate"
    }
    else {
        $cacheControl = "public, max-age=86400, stale-while-revalidate=604800"
    }

    $cpArgs = @(
        "storage", "cp",
        $file.FullName,
        "gs://$BucketName/$rel",
        "--cache-control=$cacheControl",
        "--content-type=$mime"
    )
    if (-not [string]::IsNullOrEmpty($encoding)) {
        $cpArgs += "--content-encoding=$encoding"
    }

    Write-Host ("           UPLOAD {0,-44} [{1}] {2}" -f $rel, $mime, $cacheControl)
    Invoke-GCloud -Arguments $cpArgs
}

# Upload sw.js LAST with strict no-store so clients switch atomically after assets exist!
if ($null -ne $swFile) {
    Write-Host "           UPLOAD sw.js (atomic final step)                   [no-cache, no-store, must-revalidate]"
    Invoke-GCloud -Arguments @(
        "storage", "cp",
        $swFile.FullName,
        "gs://$BucketName/sw.js",
        "--cache-control=no-cache, no-store, must-revalidate",
        "--content-type=application/javascript; charset=utf-8"
    )
}
Write-Host ""

# -----------------------------------------------------------------------------
# STEP 5/5: Cloud CDN HTTPS Load Balancer + Custom Domain Instructions
# -----------------------------------------------------------------------------
Write-Host "[Step 5/5] GCS upload complete! Attach Cloud CDN + Custom HTTPS Domain:" -ForegroundColor Green
Write-Host ""
Write-Host "  Direct GCS Public URL (testing) : https://storage.googleapis.com/$BucketName/index.html"
Write-Host "  Wired Authoritative WebSocket   : $ServerWsUrl"
Write-Host ""
Write-Host "  To enable Global Edge Cloud CDN + Custom Domain (e.g. play.yourdomain.com):" -ForegroundColor Cyan
Write-Host @"
  # 1. Create a Cloud CDN-enabled backend bucket
  gcloud compute backend-buckets create dying-horizon-pwa-backend \
    --gcs-bucket-name=$BucketName \
    --enable-cdn \
    --project=$ProjectId

  # 2. Create URL map + Google-managed SSL certificate + HTTPS proxy
  gcloud compute url-maps create dying-horizon-pwa-map \
    --default-backend-bucket=dying-horizon-pwa-backend \
    --project=$ProjectId

  gcloud compute ssl-certificates create dying-horizon-pwa-cert \
    --domains=play.yourdomain.com \
    --global --project=$ProjectId

  gcloud compute target-https-proxies create dying-horizon-pwa-proxy \
    --url-map=dying-horizon-pwa-map \
    --ssl-certificates=dying-horizon-pwa-cert \
    --global --project=$ProjectId

  # 3. Reserve global static IP & create forwarding rule (point DNS A record to this IP)
  gcloud compute addresses create dying-horizon-pwa-ip --global --project=$ProjectId
  gcloud compute forwarding-rules create dying-horizon-pwa-https \
    --address=dying-horizon-pwa-ip \
    --global \
    --target-https-proxy=dying-horizon-pwa-proxy \
    --ports=443 \
    --project=$ProjectId

  # 4. Invalidate index.html / sw.js edge cache after future deploys:
  gcloud compute url-maps invalidate-cdn-cache dying-horizon-pwa-map \
    --path="/index.html" --path="/sw.js" --path="/manifest.webmanifest" --path="/config.js" \
    --project=$ProjectId
"@
