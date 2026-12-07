# Instala el hook local pre-push de Git para TeXSync (verificacion 100% local, sin GitHub Actions)
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$hooksDir = Join-Path $repoRoot ".git\hooks"

if (-not (Test-Path $hooksDir)) {
    Write-Error "No se encontro .git\hooks en $repoRoot. Ejecuta este script desde el repositorio clonado."
    exit 1
}

$hookPath = Join-Path $hooksDir "pre-push"
$hookContent = @'
#!/usr/bin/env sh
set -e

echo "[TeXSync pre-push] Ejecutando verificacion local (TeXSync.Tools verify)..."
dotnet run --project tools/TeXSync.Tools -- verify
echo "[TeXSync pre-push] Verificacion completada en verde."
'@

# Escribir con LF para compatibilidad con Git Bash / sh en Windows
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($hookPath, ($hookContent -replace "`r`n", "`n"), $utf8NoBom)

Write-Host "Hook pre-push instalado en: $hookPath" -ForegroundColor Green
Write-Host "Prueba manual: dotnet run --project tools/TeXSync.Tools -- verify"
