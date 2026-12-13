param(
    [string]$Slim = '',
    [string]$SyncExe = '',
    [string]$TranslateExe = '',
    [string]$OutDir = '',
    [switch]$SkipTranslate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $Slim) { $Slim = Join-Path $root 'dist\WinNote.exe' }
if (-not $SyncExe) { $SyncExe = Join-Path $root 'dist\tools\winnote-sync\winnote-sync.exe' }
if (-not $OutDir) { $OutDir = Join-Path $root '4.0-package' }

if (-not $TranslateExe) {
    $candidates = @(
        (Join-Path $root '3.5-integrated\WinNote-Models\translate\winnote-translate.exe'),
        (Join-Path $root 'WinNote-Models\translate\winnote-translate.exe')
    )
    $TranslateExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

foreach ($required in @($Slim, $SyncExe)) {
    if (-not (Test-Path $required)) {
        throw "Missing required file: $required (run build.ps1 first)"
    }
}

$temp = Join-Path $env:TEMP ('winnote-pack-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force (Join-Path $temp 'translate') | Out-Null
New-Item -ItemType Directory -Force (Join-Path $temp 'sync') | Out-Null
Copy-Item $SyncExe (Join-Path $temp 'sync\winnote-sync.exe') -Force

$components = @()
$components += [ordered]@{
    name = 'sync'
    file = 'sync/winnote-sync.exe'
    target = 'WinNote-Sync/winnote-sync.exe'
}

if (-not $SkipTranslate -and $TranslateExe -and (Test-Path $TranslateExe)) {
    Copy-Item $TranslateExe (Join-Path $temp 'translate\winnote-translate.exe') -Force
    $components += [ordered]@{
        name = 'translate'
        file = 'translate/winnote-translate.exe'
        target = 'WinNote-Models/translate/winnote-translate.exe'
    }
}

$manifest = [ordered]@{ version = 1; components = $components } | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText((Join-Path $temp 'manifest.json'), $manifest, (New-Object System.Text.UTF8Encoding($false)))

$zip = Join-Path $env:TEMP ('winnote-components-' + [guid]::NewGuid().ToString('N') + '.zip')
Compress-Archive -Path (Join-Path $temp '*') -DestinationPath $zip -CompressionLevel Optimal -Force

New-Item -ItemType Directory -Force $OutDir | Out-Null
$out = Join-Path $OutDir 'WinNote.exe'
if (Test-Path $out) { Remove-Item $out -Force }

$slimStream = [System.IO.File]::OpenRead($Slim)
$zipStream = [System.IO.File]::OpenRead($zip)
$outStream = [System.IO.File]::Open($out, [System.IO.FileMode]::Create)
try {
    $slimStream.CopyTo($outStream)
    $slimLength = $slimStream.Length
    $zipStream.CopyTo($outStream)
    $zipLength = $zipStream.Length

    $footer = New-Object byte[] 40
    $magic = [System.Text.Encoding]::ASCII.GetBytes("WNNOTE40CMP`0`0`0`0`0")
    [Array]::Copy($magic, 0, $footer, 0, $magic.Length)
    [Array]::Copy([BitConverter]::GetBytes([int64]$slimLength), 0, $footer, 16, 8)
    [Array]::Copy([BitConverter]::GetBytes([int64]$zipLength), 0, $footer, 24, 8)
    [Array]::Copy([BitConverter]::GetBytes([int32]2), 0, $footer, 32, 4)
    $outStream.Write($footer, 0, $footer.Length)
} finally {
    $outStream.Close()
    $slimStream.Close()
    $zipStream.Close()
}

Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zip -Force -ErrorAction SilentlyContinue

Write-Host ("Package: {0} ({1:N1} MB)" -f $out, ((Get-Item $out).Length / 1MB))
Write-Host ("  slim: {0:N1} MB, components: {1:N1} MB" -f ($slimLength / 1MB), ($zipLength / 1MB))
