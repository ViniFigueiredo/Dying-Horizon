<#
.SYNOPSIS
    Prepares a production-ready Dying Horizon Unity WebGL PWA release bundle.

.DESCRIPTION
    Takes a Unity WebGL build directory (default: Build/WebGL) and stages an optimized
    release bundle in Build/WebGL-Release/ (and optionally copies it to
    Server/DyingHorizon.Server/wwwroot/ for single-origin local or Cloud Run hosting):
      1. Computes a deterministic SHA-256 hash over Build/* and stamps CACHE_VERSION
         (dh-pwa-<8hex>) + exact Build/* precache URL list inside sw.js.
      2. Optionally injects window.DH_CONFIG = { serverUrl: "..." } into config.js
         (used for Tier-2 Split GCS + Cloud CDN deployments).
      3. Pre-compresses app-shell text assets (index.html, manifest.webmanifest,
         pwa.css, pwa.js, config.js, Build/*.loader.js) to .br (via brotli/uv if
         available) and .gz (via .NET GZipStream).
      4. Prints a Mobile Bundle Size Report with 4G/5G load-time estimates and a
         warning if total transfer size exceeds 15 MB.

.EXAMPLE
    .\Deploy\gcp\prepare-pwa-release.ps1 -CopyToServerWwwroot

.EXAMPLE
    .\Deploy\gcp\prepare-pwa-release.ps1 -SourceDir Build\WebGL -OutputDir Build\WebGL-Release -ServerUrl wss://dying-horizon-server-xxx.run.app/ws
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [string]$SourceDir = "Build/WebGL",

    [Parameter(Mandatory = $false)]
    [string]$OutputDir = "Build/WebGL-Release",

    [Parameter(Mandatory = $false)]
    [switch]$CopyToServerWwwroot,

    [Parameter(Mandatory = $false)]
    [string]$ServerUrl = "",

    [Parameter(Mandatory = $false)]
    [switch]$SkipCompression
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path

function Resolve-RepoPath {
    param([string]$InputPath)
    if ([System.IO.Path]::IsPathRooted($InputPath)) {
        return [System.IO.Path]::GetFullPath($InputPath)
    }
    return [System.IO.Path]::GetFullPath((Join-Path $repoRoot $InputPath))
}

function Compress-GzipFile {
    param(
        [string]$InputFile,
        [string]$OutputFile
    )
    $inStream = [System.IO.File]::OpenRead($InputFile)
    try {
        $outStream = [System.IO.File]::Create($OutputFile)
        try {
            $gzip = New-Object System.IO.Compression.GZipStream(
                $outStream,
                [System.IO.Compression.CompressionLevel]::Optimal
            )
            try {
                $inStream.CopyTo($gzip)
            }
            finally {
                $gzip.Dispose()
            }
        }
        finally {
            $outStream.Dispose()
        }
    }
    finally {
        $inStream.Dispose()
    }
}

function Try-CompressBrotliFiles {
    param([string[]]$Files)
    if ($Files.Count -eq 0) {
        return $false
    }

    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $tmpPy = Join-Path ([System.IO.Path]::GetTempPath()) ("dh-brotli-" + [Guid]::NewGuid().ToString("N") + ".py")
    try {
        # Option 1: native brotli CLI
        $brotliCli = Get-Command brotli -ErrorAction SilentlyContinue
        if ($null -ne $brotliCli) {
            foreach ($f in $Files) {
                & $brotliCli.Source -f -q 11 -o "$f.br" $f 2>$null
                if ($LASTEXITCODE -ne 0) { return $false }
                if ((Get-Item "$f.br").Length -ge (Get-Item $f).Length) {
                    Remove-Item "$f.br" -Force
                }
            }
            return $true
        }

        @'
import sys, brotli
for path in sys.argv[1:]:
    with open(path, "rb") as fin:
        raw = fin.read()
    comp = brotli.compress(raw, quality=11)
    if len(comp) < len(raw):
        with open(path + ".br", "wb") as fout:
            fout.write(comp)
'@ | Set-Content -Path $tmpPy -Encoding UTF8

        # Option 2: uv run --with brotli (avoids Windows Store python.exe App Execution Alias stub)
        $uvCmd = Get-Command uv -ErrorAction SilentlyContinue
        if ($null -ne $uvCmd) {
            & $uvCmd.Source run --quiet --with brotli python $tmpPy @Files 2>$null
            if ($LASTEXITCODE -eq 0) { return $true }
        }

        # Option 3: local python / python3 with brotli module installed
        foreach ($pyName in @("python3", "python")) {
            $pyCmd = Get-Command $pyName -ErrorAction SilentlyContinue
            if ($null -eq $pyCmd) { continue }
            if ($pyCmd.Source -like "*WindowsApps*") { continue }
            & $pyCmd.Source $tmpPy @Files 2>$null
            if ($LASTEXITCODE -eq 0) { return $true }
        }

        return $false
    }
    finally {
        if (Test-Path $tmpPy) { Remove-Item $tmpPy -Force -ErrorAction SilentlyContinue }
        $ErrorActionPreference = $prevEap
    }
}

function Format-ByteSize {
    param([long]$Bytes)
    if ($Bytes -ge 1048576) {
        return "{0:N2} MB" -f ($Bytes / 1048576.0)
    }
    return "{0:N1} KB" -f ($Bytes / 1024.0)
}

$resolvedSource = Resolve-RepoPath -InputPath $SourceDir
$resolvedOutput = Resolve-RepoPath -InputPath $OutputDir
$wwwrootDir = Join-Path $repoRoot "Server\DyingHorizon.Server\wwwroot"

if (-not (Test-Path $resolvedSource)) {
    throw "Unity WebGL build directory not found: $resolvedSource`nBuild it first in Unity 6 via: DyingHorizon -> WebGL -> Build Optimized PWA"
}
if (-not (Test-Path (Join-Path $resolvedSource "index.html"))) {
    throw "Missing index.html in '$resolvedSource'. Ensure a valid Unity WebGL build exists."
}
if (-not (Test-Path (Join-Path $resolvedSource "Build"))) {
    throw "Missing Build/ subdirectory in '$resolvedSource'. Ensure a valid Unity WebGL build exists."
}

Write-Host "=== Dying Horizon PWA Release Packager ===" -ForegroundColor Cyan
Write-Host "Source : $resolvedSource"
Write-Host "Output : $resolvedOutput"
Write-Host ""

# 1. Stage clean output directory
if (Test-Path $resolvedOutput) {
    Remove-Item -Path $resolvedOutput -Recurse -Force
}
New-Item -ItemType Directory -Path $resolvedOutput -Force | Out-Null
Copy-Item -Path (Join-Path $resolvedSource "*") -Destination $resolvedOutput -Recurse -Force

# 2. Compute deterministic SHA-256 content hash over Build/*
$buildDir = Join-Path $resolvedOutput "Build"
$buildFiles = @(Get-ChildItem -Path $buildDir -File -Recurse | Sort-Object { $_.FullName.Substring($buildDir.Length).Replace("\", "/") })
if ($buildFiles.Count -eq 0) {
    throw "No files found inside '$buildDir'."
}

$sha = [System.Security.Cryptography.SHA256]::Create()
$precacheUrls = New-Object System.Collections.Generic.List[string]
try {
    foreach ($file in $buildFiles) {
        $rel = $file.FullName.Substring($buildDir.Length).TrimStart("\", "/").Replace("\", "/")
        $relBytes = [System.Text.Encoding]::UTF8.GetBytes($rel + "`n")
        [void]$sha.TransformBlock($relBytes, 0, $relBytes.Length, $null, 0)

        $fileBytes = [System.IO.File]::ReadAllBytes($file.FullName)
        [void]$sha.TransformBlock($fileBytes, 0, $fileBytes.Length, $null, 0)

        if (-not ($rel -match "\.symbols\.json(\.br|\.gz)?$")) {
            $precacheUrls.Add("./Build/$rel")
        }
    }
    [void]$sha.TransformFinalBlock([byte[]]@(), 0, 0)
    $hashHex = ([System.BitConverter]::ToString($sha.Hash) -replace "-", "").ToLowerInvariant()
}
finally {
    $sha.Dispose()
}

$shortHash = $hashHex.Substring(0, 8)
$cacheVersion = "dh-pwa-$shortHash"
Write-Host "[1/4] Computed Build/ SHA-256 fingerprint: $cacheVersion ($($buildFiles.Count) build artifacts)" -ForegroundColor Yellow

# 3. Stamp CACHE_VERSION and precache list into sw.js
$swPath = Join-Path $resolvedOutput "sw.js"
if (Test-Path $swPath) {
    $swContent = [System.IO.File]::ReadAllText($swPath, [System.Text.Encoding]::UTF8)

    # Stamp CACHE_VERSION via placeholder token or const declaration
    if ($swContent.Contains("__DH_CACHE_VERSION__")) {
        $swContent = $swContent.Replace("__DH_CACHE_VERSION__", $cacheVersion)
    }
    $swContent = [System.Text.RegularExpressions.Regex]::Replace(
        $swContent,
        '(const\s+CACHE_VERSION\s*=\s*)["''][^"'']*["''](\s*;)',
        "`$1`"$cacheVersion`"`$2"
    )

    $urlsJson = "[" + (($precacheUrls | ForEach-Object { "`"$_`"" }) -join ", ") + "]"
    $injectedList = $false
    if ($swContent.Contains("__DH_BUILD_PRECACHE_URLS__")) {
        $swContent = $swContent.Replace("__DH_BUILD_PRECACHE_URLS__", $urlsJson)
        $injectedList = $true
    }
    if ($swContent.Contains("__DH_PRECACHE_BUILD_FILES__")) {
        $swContent = $swContent.Replace("__DH_PRECACHE_BUILD_FILES__", $urlsJson)
        $injectedList = $true
    }

    if (-not $injectedList) {
        $arrayRegex = '(const\s+(?:BUILD_PRECACHE_URLS|PRECACHE_BUILD_FILES|UNITY_BUILD_ASSETS)\s*=\s*)\[[\s\S]*?\](\s*;)'
        if ([System.Text.RegularExpressions.Regex]::IsMatch($swContent, $arrayRegex)) {
            $swContent = [System.Text.RegularExpressions.Regex]::Replace(
                $swContent,
                $arrayRegex,
                "`$1$urlsJson`$2"
            )
            $injectedList = $true
        }
    }

    if (-not $injectedList) {
        $headerLine = "const BUILD_PRECACHE_URLS = $urlsJson;`n"
        $swContent = $headerLine + $swContent
    }

    [System.IO.File]::WriteAllText($swPath, $swContent, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "      Stamped sw.js -> CACHE_VERSION=$cacheVersion, precache count=$($precacheUrls.Count)"
}
else {
    Write-Host "      Warning: sw.js not found in $resolvedOutput (skipping Service Worker stamp)." -ForegroundColor DarkYellow
}

# 4. Optional config.js injection for split CDN / custom server URL deployments
if (-not [string]::IsNullOrWhiteSpace($ServerUrl)) {
    $escapedUrl = $ServerUrl.Replace("\", "\\").Replace('"', '\"')
    $configContent = @"
// Auto-generated by Dying Horizon PWA Release Packager
window.DH_CONFIG = Object.assign({}, window.DH_CONFIG || {}, {
  serverUrl: "$escapedUrl"
});
"@
    $configPath = Join-Path $resolvedOutput "config.js"
    [System.IO.File]::WriteAllText($configPath, $configContent, (New-Object System.Text.UTF8Encoding($false)))

    $indexPath = Join-Path $resolvedOutput "index.html"
    $indexContent = [System.IO.File]::ReadAllText($indexPath, [System.Text.Encoding]::UTF8)
    if ($indexContent -notmatch 'src\s*=\s*["'']\.?/?config\.js["'']') {
        $indexContent = [System.Text.RegularExpressions.Regex]::Replace(
            $indexContent,
            '</head>',
            "  <script src=`"config.js`"></script>`n</head>",
            [System.Text.RegularExpressions.RegexOptions]::IgnoreCase
        )
        [System.IO.File]::WriteAllText($indexPath, $indexContent, (New-Object System.Text.UTF8Encoding($false)))
    }
    Write-Host "      Injected config.js -> serverUrl=$ServerUrl"
}

# 5. Pre-compress app-shell text assets (.br via brotli/uv if available + .gz via GZipStream)
if (-not $SkipCompression) {
    Write-Host "[2/4] Pre-compressing app-shell text assets..." -ForegroundColor Yellow
    $shellTargets = New-Object System.Collections.Generic.List[string]
    foreach ($name in @("index.html", "manifest.webmanifest", "pwa.css", "pwa.js", "config.js")) {
        $candidate = Join-Path $resolvedOutput $name
        if (Test-Path $candidate) {
            $shellTargets.Add($candidate)
        }
    }
    foreach ($loader in @(Get-ChildItem -Path $buildDir -Filter "*.loader.js" -File)) {
        $shellTargets.Add($loader.FullName)
    }

    $brOk = Try-CompressBrotliFiles -Files $shellTargets.ToArray()
    $gzCount = 0
    foreach ($target in $shellTargets) {
        $gzPath = "$target.gz"
        Compress-GzipFile -InputFile $target -OutputFile $gzPath
        $origLen = (Get-Item $target).Length
        $gzLen = (Get-Item $gzPath).Length
        if ($gzLen -ge $origLen) {
            Remove-Item $gzPath -Force
        }
        else {
            $gzCount++
        }
    }

    $brSummary = if ($brOk) { "enabled" } else { "unavailable (using .gz fallback)" }
    Write-Host "      Brotli (.br): $brSummary | Gzip (.gz): $gzCount files compressed"
}
else {
    Write-Host "[2/4] Skipping app-shell pre-compression (-SkipCompression)." -ForegroundColor DarkGray
}

# 6. Optionally copy staged release into Server/DyingHorizon.Server/wwwroot/
if ($CopyToServerWwwroot) {
    Write-Host "[3/4] Copying staged PWA release into Server/DyingHorizon.Server/wwwroot/..." -ForegroundColor Yellow
    if (-not (Test-Path $wwwrootDir)) {
        New-Item -ItemType Directory -Path $wwwrootDir -Force | Out-Null
    }
    Get-ChildItem -Path $wwwrootDir -Force | Where-Object { $_.Name -ne ".gitkeep" } | Remove-Item -Recurse -Force
    Copy-Item -Path (Join-Path $resolvedOutput "*") -Destination $wwwrootDir -Recurse -Force
    Write-Host "      Staged into $wwwrootDir"
}
else {
    Write-Host "[3/4] Skipping wwwroot copy (pass -CopyToServerWwwroot to stage for single-origin server)." -ForegroundColor DarkGray
}

# 7. Mobile Bundle Size Report (wire transfer size accounting for pre-compressed variants)
Write-Host "[4/4] Mobile Bundle Size Report:" -ForegroundColor Yellow
Write-Host ""
Write-Host ("  {0,-48} {1,12}  {2}" -f "Asset (Wire Payload)", "Size", "Encoding")
Write-Host ("  " + ("-" * 74))

$allFiles = @(Get-ChildItem -Path $resolvedOutput -File -Recurse | Sort-Object { $_.FullName.Substring($resolvedOutput.Length).Replace("\", "/") })
$reported = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
[long]$totalWireBytes = 0

foreach ($file in $allFiles) {
    $rel = $file.FullName.Substring($resolvedOutput.Length).TrimStart("\", "/").Replace("\", "/")
    if ($rel -match "\.symbols\.json(\.br|\.gz)?$") { continue }

    # Skip sidecar .br/.gz when their uncompressed base asset exists (counted via base asset's wire size)
    if (($rel.EndsWith(".br") -or $rel.EndsWith(".gz")) -and (Test-Path $file.FullName.Substring(0, $file.FullName.Length - 3))) {
        continue
    }

    if (-not $reported.Add($rel)) { continue }

    $wireBytes = $file.Length
    $encoding = "identity"
    if ($rel.EndsWith(".br")) {
        $encoding = "br (native)"
    }
    elseif ($rel.EndsWith(".gz")) {
        $encoding = "gzip (native)"
    }
    elseif (Test-Path ($file.FullName + ".br")) {
        $wireBytes = (Get-Item ($file.FullName + ".br")).Length
        $encoding = "br (sidecar)"
    }
    elseif (Test-Path ($file.FullName + ".gz")) {
        $wireBytes = (Get-Item ($file.FullName + ".gz")).Length
        $encoding = "gzip (sidecar)"
    }

    $totalWireBytes += $wireBytes
    Write-Host ("  {0,-48} {1,12}  {2}" -f $rel, (Format-ByteSize -Bytes $wireBytes), $encoding)
}

Write-Host ("  " + ("-" * 74))
$totalMb = $totalWireBytes / 1048576.0
$secSlow4g = $totalWireBytes / 1250000.0   # 10 Mbps
$secFast4g = $totalWireBytes / 3125000.0   # 25 Mbps
$sec5g = $totalWireBytes / 12500000.0      # 100 Mbps

Write-Host ("  TOTAL COLD MOBILE DOWNLOAD : {0} ({1:N0} bytes)" -f (Format-ByteSize -Bytes $totalWireBytes), $totalWireBytes) -ForegroundColor Cyan
Write-Host ("  Est. Cold Load Time        : 4G (10 Mbps) ~{0:N1}s | Fast 4G (25 Mbps) ~{1:N1}s | 5G/Wi-Fi ~{2:N1}s" -f $secSlow4g, $secFast4g, $sec5g)
Write-Host "  Est. Repeat Visit (SW)     : < 0.5s (cached in Service Worker '$cacheVersion')"

if ($totalWireBytes -gt 15728640) {
    Write-Host ""
    Write-Host ("  [WARNING] Total mobile bundle size ({0:N2} MB) exceeds the 15.00 MB budget!" -f $totalMb) -ForegroundColor Yellow
    Write-Host "            Check Brotli compression, ManagedStrippingLevel.High, DiskSizeLTO, shader stripping, and texture sizes." -ForegroundColor Yellow
}
else {
    Write-Host ""
    Write-Host ("  [OK] Mobile bundle size ({0:N2} MB) is within the 15.00 MB target budget." -f $totalMb) -ForegroundColor Green
}
