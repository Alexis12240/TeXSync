# Compila las pruebas con Native AOT, como la app que se publica, y las pasa: encuentra lo que solo falla en nativo.
#Requires -Version 7
# Tarda unos minutos. Con -Clase, solo esa: ./probar-nativo.ps1 -Clase TexTests
param([string] $Clase)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$tests = Join-Path $root 'artifacts/bin/TeXSync.Tests/nativo' # Las pruebas buscan sus archivos subiendo desde su carpeta.

# El instalador usa archivos de la app, y las pruebas no lo tocan: que al menos compile.
dotnet build (Join-Path $root 'src/TeXSync.Setup') -c Release -r win-x64 -nologo
if ($LASTEXITCODE -ne 0) { throw 'No compila el instalador.' }

# En otra carpeta: así no se mezcla con lo compilado para .NET.
dotnet publish (Join-Path $root 'tests/TeXSync.Tests') -c Release -p:Nativo=true --artifacts-path (Join-Path $root 'artifacts/nativo') -o $tests -nologo
if ($LASTEXITCODE -ne 0) { throw 'No se pudieron compilar las pruebas.' }

$program = Join-Path $tests ($IsWindows ? 'TeXSync.Tests.exe' : 'TeXSync.Tests')
$only = $Clase ? @('-class', "TeXSync.Tests.$Clase") : @()
$told = & $program @only -noColor
$told | Select-String -SimpleMatch '[FAIL]', 'Total:' | ForEach-Object { $_.Line.Trim() }
$told | Set-Content (Join-Path $root 'artifacts/nativo/pruebas.log')
exit $LASTEXITCODE
