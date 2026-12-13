$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\WinNote\WinNote.csproj'
$dist = Join-Path $root 'dist'

Write-Host 'Publishing WinNote (self-contained single file)...'
dotnet publish $project -c Release -r win-x64 --self-contained true -o $dist

$go = Get-Command go -ErrorAction SilentlyContinue
$sidecarSrc = Join-Path $root 'tools\winnote-sync'
$sidecarOut = Join-Path $dist 'tools\winnote-sync\winnote-sync.exe'
if ($go) {
    Write-Host 'Building sync sidecar (Go)...'
    New-Item -ItemType Directory -Force (Split-Path -Parent $sidecarOut) | Out-Null
    Push-Location $sidecarSrc
    try {
        & $go.Source build -trimpath -ldflags="-s -w" -o $sidecarOut .
    } finally {
        Pop-Location
    }
} else {
    Write-Host 'Go not found; skipping sync sidecar build.'
}

Copy-Item (Join-Path $dist 'WinNote.exe') (Join-Path $root 'WinNote.exe') -Force
Write-Host "Built: $(Join-Path $root 'WinNote.exe')"
