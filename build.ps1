$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\WinNote\WinNote.csproj'
$dist = Join-Path $root 'dist'

Write-Host 'Publishing WinNote (self-contained single file)...'
dotnet publish $project -c Release -r win-x64 --self-contained true -o $dist

# 网盘同步改成侧载 C# 组件：WinNote-Models\Sync\WinNote.Sync.dll
Write-Host 'Building sync component (C#)...'
$syncProject = Join-Path $root 'src\WinNote.Sync\WinNote.Sync.csproj'
dotnet build $syncProject -c Release -nologo | Out-Host
$syncDll = Join-Path $root 'src\WinNote.Sync\bin\Release\net10.0\WinNote.Sync.dll'
$syncOut = Join-Path $dist 'WinNote-Models\Sync\WinNote.Sync.dll'
New-Item -ItemType Directory -Force (Split-Path -Parent $syncOut) | Out-Null
Copy-Item $syncDll $syncOut -Force

Copy-Item (Join-Path $dist 'WinNote.exe') (Join-Path $root 'WinNote.exe') -Force
Write-Host "Built: $(Join-Path $root 'WinNote.exe')"
