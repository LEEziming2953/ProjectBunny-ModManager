<#
.SYNOPSIS
  Build Project Bunny DirectX12 (release-fast-u) + dx12_runtime_audit (pr-audit),
  run mandatory WARP audits, and safely 3-way deploy d3d12.dll (never kills ZenlessZoneZero.exe).
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\build_audit_deploy.ps1 -Deploy -Version "v3-preskin-rabbitfx-v1.3.48"
#>
param(
    [string]$RepoRoot = "D:\ProjectBunny-preskin-pr",
    [string]$PublishRuntimeDir = "D:\ProjectBunny-Test\ModManager\publish\runtime",
    [string]$GameDir = "D:\Program Files\miHoYo Launcher\games\ZenlessZoneZero Game",
    [switch]$Deploy,
    [string]$Version = "",
    [string]$Notes = ""
)

$ErrorActionPreference = "Stop"

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -property installationPath
$vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
if (-not (Test-Path $vcvars)) {
    Write-Error "vcvars64.bat not found via vswhere."
    exit 1
}

$relBuild = Join-Path $RepoRoot "build\release-fast-u"
$audBuild = Join-Path $RepoRoot "build\pr-audit"
if (-not (Test-Path $audBuild)) {
    $audBuild = Join-Path $RepoRoot "build\pr-audit-u"
}

Write-Host "=== 1. Building DirectX12 ($relBuild) and dx12_runtime_audit ($audBuild) ==="
cmd.exe /c "`"$vcvars`" >nul && cmake --build `"$relBuild`" --target DirectX12 -j && cmake --build `"$audBuild`" --target dx12_runtime_audit -j"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$auditExe = Join-Path $audBuild "src\DirectX12\audit\dx12_runtime_audit.exe"
Write-Host "=== 2. Running mandatory WARP audits ==="
$auditCases = @(
    @(),
    @("--custom-compute-commands"),
    @("--ordered-graphics-srv"),
    @("--skin-probe"),
    @("--gpu-index-gate")
)
foreach ($argsList in $auditCases) {
    $label = if ($argsList.Count -eq 0) { "(default)" } else { $argsList -join " " }
    Write-Host "  Running audit $label ..."
    & $auditExe @argsList
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Audit failed for $label (exit=$LASTEXITCODE)"
        exit $LASTEXITCODE
    }
}

$builtDll = Join-Path $relBuild "src\DirectX12\d3d12.dll"
$sha = (Get-FileHash $builtDll -Algorithm SHA256).Hash.ToLower()
Write-Host "=== Built d3d12.dll SHA-256: $sha ==="

if ($Deploy) {
    $gameProc = Get-Process -Name "ZenlessZoneZero" -ErrorAction SilentlyContinue
    if ($gameProc) {
        Write-Error "ZenlessZoneZero.exe is running (PID=$($gameProc.Id -join ',')). Close the game before deploying d3d12.dll (NEVER kill it)."
        exit 1
    }
    $pubDll = Join-Path $PublishRuntimeDir "d3d12.dll"
    $gameDll = Join-Path $GameDir "d3d12.dll"
    Copy-Item $builtDll $pubDll -Force
    Copy-Item $builtDll $gameDll -Force
    Write-Host "=== 3-Way SHA-256 Verification ==="
    foreach ($p in @($builtDll, $pubDll, $gameDll)) {
        Write-Host ("  {0}  {1}" -f (Get-FileHash $p -Algorithm SHA256).Hash.ToLower(), $p)
    }
    if ($Version) {
        $branch = (git -C $RepoRoot rev-parse --abbrev-ref HEAD).Trim()
        $commit = (git -C $RepoRoot rev-parse --short HEAD).Trim()
        $metaPath = Join-Path $PublishRuntimeDir "runtime-meta.json"
        $metaObj = [ordered]@{
            commit = "$commit ($branch)"
            sourceRepo = "https://github.com/lsCoding666/ProjectBunny"
            sha256 = $sha
            version = $Version
            notes = $(if ($Notes) { $Notes } else { "Release build $Version" })
        }
        $json = $metaObj | ConvertTo-Json -Depth 4
        [System.IO.File]::WriteAllText($metaPath, $json + "`n", (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "Updated $metaPath (UTF-8 no BOM)"
    }
}
