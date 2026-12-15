<#
.SYNOPSIS
    One-command local launcher for the Dying Horizon Authoritative Dedicated Server (.NET 8).
.EXAMPLE
    .\Server\run-local.ps1
    .\Server\run-local.ps1 -Port 8080 -WorldSeed 2026 -MaxPlayers 100
#>
[CmdletBinding()]
param(
    [int]$Port = $(if ($env:DH_PORT) { [int]$env:DH_PORT } elseif ($env:PORT) { [int]$env:PORT } else { 8080 }),
    [int]$WorldSeed = $(if ($env:DH_WORLD_SEED) { [int]$env:DH_WORLD_SEED } else { 2026 }),
    [int]$ChunksX = $(if ($env:DH_CHUNKS_X) { [int]$env:DH_CHUNKS_X } else { 16 }),
    [int]$ChunksY = $(if ($env:DH_CHUNKS_Y) { [int]$env:DH_CHUNKS_Y } else { 16 }),
    [int]$MaxPlayers = $(if ($env:DH_MAX_PLAYERS) { [int]$env:DH_MAX_PLAYERS } else { 100 }),
    [int]$TickRate = $(if ($env:DH_TICK_RATE) { [int]$env:DH_TICK_RATE } else { 20 }),
    [double]$AoiRadius = $(if ($env:DH_AOI_RADIUS) { [double]$env:DH_AOI_RADIUS } else { 28 }),
    [switch]$PvpEnabled,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Resolve-DotnetExecutable {
    $userDotnet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
    if (Test-Path $userDotnet) {
        return $userDotnet
    }

    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    throw "Could not locate .NET 8 SDK ('dotnet'). Install .NET 8 SDK or add ~/.dotnet to PATH."
}

$dotnetExe = Resolve-DotnetExecutable
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $PSScriptRoot "DyingHorizon.Server\DyingHorizon.Server.csproj"

if (-not (Test-Path $projectPath)) {
    throw "Server project not found at: $projectPath"
}

$env:PORT = "$Port"
$env:DH_PORT = "$Port"
$env:DH_WORLD_SEED = "$WorldSeed"
$env:DH_CHUNKS_X = "$ChunksX"
$env:DH_CHUNKS_Y = "$ChunksY"
$env:DH_MAX_PLAYERS = "$MaxPlayers"
$env:DH_TICK_RATE = "$TickRate"
$env:DH_AOI_RADIUS = "$AoiRadius"
if ($PvpEnabled.IsPresent) {
    $env:DH_PVP_ENABLED = "true"
}
elseif (-not $env:DH_PVP_ENABLED) {
    $env:DH_PVP_ENABLED = "false"
}

Write-Host "==============================================================" -ForegroundColor Cyan
Write-Host "  Dying Horizon - Authoritative Dedicated Server (.NET 8)" -ForegroundColor Cyan
Write-Host "==============================================================" -ForegroundColor Cyan
Write-Host "  dotnet       : $dotnetExe"
Write-Host "  WebSocket    : ws://127.0.0.1:$Port/ws" -ForegroundColor Green
Write-Host "  Status JSON  : http://127.0.0.1:$Port/status" -ForegroundColor Green
Write-Host "  Healthz      : http://127.0.0.1:$Port/healthz"
Write-Host "  Metrics      : http://127.0.0.1:$Port/metrics"
Write-Host "  World Config : seed=$WorldSeed, chunks=${ChunksX}x${ChunksY}, tick=${TickRate}Hz, maxPlayers=$MaxPlayers, AOI=$AoiRadius"
Write-Host "==============================================================" -ForegroundColor Cyan

Push-Location $repoRoot
try {
    & $dotnetExe run --configuration $Configuration --project $projectPath
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
