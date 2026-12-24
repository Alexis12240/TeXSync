# Hace el instalador: artifacts/TeXSync-<versión>.exe. En Windows, con el SDK de .NET 10 y las herramientas de C++ de Visual Studio
#Requires -Version 7
# (las pide Native AOT). La versión sale de Directory.Build.props. Los pasos para publicarlo están en docs/publicar.md.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path $root 'artifacts/instalador'
$app = Join-Path $work 'app'
$zip = Join-Path $work 'TeXSync.zip'

function Publish([string] $project, [string] $output, [string[]] $more) {
    dotnet publish (Join-Path $root $project) -c Release -r win-x64 -o $output -nologo @more
    if ($LASTEXITCODE -ne 0) { throw "No se pudo publicar $project." }
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }

Publish 'src/TeXSync.App' $app @()
Rename-Item (Join-Path $app 'TeXSync.App.exe') 'TeXSync.exe'
Copy-Item (Join-Path $root 'texsync-icon-pack/FileType/TeXSyncDocument.ico') $app
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD_PARTY_NOTICES.md') $app
Get-ChildItem $app -Recurse -Include *.pdb, *.xml | Remove-Item
Compress-Archive (Join-Path $app '*') $zip -CompressionLevel Optimal

Publish 'src/TeXSync.Setup' (Join-Path $work 'setup') @("-p:Payload=$zip")
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$installer = Join-Path $root "artifacts/TeXSync-$version.exe"
Move-Item (Join-Path $work 'setup/TeXSync.Setup.exe') $installer -Force
'{0}  {1:0.0} MB' -f $installer, ((Get-Item $installer).Length / 1MB)
