<#
    SafeBrowser - build / publish script (PowerShell)

    Usage:
      .\build.ps1              # framework-dependent single-file exe (small, needs .NET 9 runtime)
      .\build.ps1 -SelfContained   # portable exe that embeds the runtime (large, ~150 MB)
      .\build.ps1 -Run             # build then launch the exe
      .\build.ps1 -Clean           # wipe bin/obj/publish before building
#>
[CmdletBinding()]
param(
    [switch]$SelfContained,
    [switch]$Run,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
Set-Location -Path $PSScriptRoot

function Fail([string]$msg) { Write-Host "[ERROR] $msg" -ForegroundColor Red; exit 1 }

# --- Preconditions ---
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Fail ".NET SDK not found. Install .NET 9 SDK from https://dotnet.microsoft.com/download"
}

# Stop running instances so we can overwrite the exe
Get-Process -Name SafeBrowser -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "[stop] Killing running SafeBrowser.exe (PID $($_.Id))" -ForegroundColor DarkYellow
    $_ | Stop-Process -Force
}

if ($Clean) {
    Write-Host "[clean] Removing bin/, obj/, publish/" -ForegroundColor DarkCyan
    Remove-Item -Recurse -Force bin, obj, publish -ErrorAction SilentlyContinue
}

# Regenerate icon if missing
if (-not (Test-Path "app.ico")) {
    Write-Host "[icon] Generating app.ico" -ForegroundColor DarkCyan
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\make-icon.ps1"
    if ($LASTEXITCODE -ne 0) { Fail "Icon generation failed" }
}

$publishArgs = @(
    'publish',
    '-c', 'Release',
    '-r', 'win-x64',
    '-p:PublishSingleFile=true',
    '-o', 'publish',
    '-nologo'
)

if ($SelfContained) {
    $publishArgs += '--self-contained'; $publishArgs += 'true'
    $publishArgs += '-p:IncludeNativeLibrariesForSelfExtract=true'
    Write-Host "[build] Self-contained publish (portable, larger)" -ForegroundColor Cyan
} else {
    $publishArgs += '--self-contained'; $publishArgs += 'false'
    Write-Host "[build] Framework-dependent publish (requires .NET 9 Desktop Runtime)" -ForegroundColor Cyan
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { Fail "Build failed" }

$exe = Join-Path $PSScriptRoot 'publish\SafeBrowser.exe'
if (-not (Test-Path $exe)) { Fail "Build succeeded but exe not found: $exe" }

$size = [math]::Round((Get-Item $exe).Length / 1MB, 2)
Write-Host "[done] $exe ($size MB)" -ForegroundColor Green

if ($Run) {
    Write-Host "[run] Launching SafeBrowser..." -ForegroundColor Green
    Start-Process -FilePath $exe
}
