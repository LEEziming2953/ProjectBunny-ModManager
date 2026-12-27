<#
.SYNOPSIS
  Capture a 5-second administrator ETW CPU profile + nvidia-smi GPU snapshot for ZenlessZoneZero.exe,
  and optionally compile & run etl_prof.exe against d3d12.pdb.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\capture_etw.ps1 -OutEtl C:\Temp\wave13_cpu.etl -Analyze
#>
param(
    [string]$OutEtl = "D:\ProjectBunny-Test\DX12-Perf-KB\scripts\latest_cpu.etl",
    [int]$Seconds = 5,
    [string]$PdbDir = "D:\ProjectBunny-preskin-pr\build\release-fast-u\src\DirectX12",
    [switch]$Analyze
)

$ErrorActionPreference = "Stop"

$proc = Get-Process -Name "ZenlessZoneZero" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) {
    Write-Error "ZenlessZoneZero.exe is not running."
    exit 1
}
Write-Host ("Target PID={0}  WS={1:N1} MB" -f $proc.Id, ($proc.WorkingSet64 / 1MB))

$nvsmi = Get-Command nvidia-smi -ErrorAction SilentlyContinue
if ($nvsmi) {
    $gpuBefore = & nvidia-smi --query-gpu=utilization.gpu,utilization.memory,memory.used,memory.total,clocks.gr,power.draw --format=csv,noheader,nounits
    Write-Host "GPU before: $gpuBefore"
}

Write-Host "Starting WPR CPU capture ($Seconds s)..."
& wpr.exe -start CPU -filemode
if ($LASTEXITCODE -ne 0) {
    Write-Error "wpr.exe -start CPU failed (requires Administrator privileges)."
    exit $LASTEXITCODE
}
Start-Sleep -Seconds $Seconds
& wpr.exe -stop $OutEtl
if ($LASTEXITCODE -ne 0) {
    Write-Error "wpr.exe -stop failed."
    exit $LASTEXITCODE
}
Write-Host "Saved ETW trace: $OutEtl"

if ($nvsmi) {
    $gpuAfter = & nvidia-smi --query-gpu=utilization.gpu,utilization.memory,memory.used,memory.total,clocks.gr,power.draw --format=csv,noheader,nounits
    Write-Host "GPU after : $gpuAfter"
}

if ($Analyze) {
    $etwDir = Join-Path $PSScriptRoot "etw"
    $profExe = Join-Path $etwDir "etl_prof.exe"
    $profCpp = Join-Path $etwDir "etl_prof.cpp"
    if (-not (Test-Path $profExe)) {
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        $vsPath = & $vswhere -latest -products * -property installationPath
        $vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
        Write-Host "Building etl_prof.exe..."
        cmd.exe /c "`"$vcvars`" >nul && cl /O2 /EHsc /std:c++20 /Fe:`"$profExe`" `"$profCpp`" advapi32.lib tdh.lib dbghelp.lib"
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    Write-Host "Running etl_prof.exe on PID=$($proc.Id)..."
    & $profExe $OutEtl $proc.Id $PdbDir
}
