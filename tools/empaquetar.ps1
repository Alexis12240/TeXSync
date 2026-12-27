# Hace el instalador: artifacts/TeXSync-<versión>.exe. En Windows, con el SDK de .NET 10 y las herramientas de C++ de Visual Studio
#Requires -Version 7
# (las pide Native AOT). La versión sale de Directory.Build.props. Los pasos para publicarlo están en docs/publicar.md.
# Con -Commit solo sigue si lo que se compila es exactamente ese commit, sin cambios.
param([string] $Commit)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path $root 'artifacts/instalador'
$app = Join-Path $work 'app'
$zip = Join-Path $work 'TeXSync.zip'

function Publish([string] $project, [string] $output, [string[]] $more) {
    dotnet publish (Join-Path $root $project) -c Release -r win-x64 -o $output -nologo @more
    if ($LASTEXITCODE -ne 0) { throw "No se pudo publicar $project." }
}

if ($Commit) {
    $now = git -C $root rev-parse HEAD
    if (!$now.StartsWith($Commit, [StringComparison]::OrdinalIgnoreCase)) { throw "Aquí está el commit $now, no $Commit." }
    if (git -C $root status --porcelain --untracked-files=no) { throw 'Hay cambios sin guardar en un commit.' }
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }

Publish 'src/TeXSync.App' $app @()
if (Get-ChildItem $app -Filter 'TeXSync.*.dll') { throw 'La app no salió en nativo: hay bibliotecas de .NET a su lado.' }
Rename-Item (Join-Path $app 'TeXSync.App.exe') 'TeXSync.exe'
Copy-Item (Join-Path $root 'texsync-icon-pack/FileType/TeXSyncDocument.ico') $app
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD_PARTY_NOTICES.md') $app
Get-ChildItem $app -Recurse -Include *.pdb, *.xml | Remove-Item
Compress-Archive (Join-Path $app '*') $zip -CompressionLevel Optimal

Publish 'src/TeXSync.Setup' (Join-Path $work 'setup') @("-p:Payload=$zip")
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$installer = Join-Path $root "artifacts/TeXSync-$version.exe"
Move-Item (Join-Path $work 'setup/TeXSync.Setup.exe') $installer -Force
''
"Instalador  $installer"
"Tamaño      $((Get-Item $installer).Length) bytes"
"SHA-256     $((Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant())"
'Instalado   {0:0} MB' -f ((Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
