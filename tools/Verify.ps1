param(
    [string]$Flatc = 'flatc',
    [string]$CargoDeny = 'cargo-deny'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = Split-Path -Parent $PSScriptRoot

& "$PSScriptRoot/Verify-Architecture.ps1"
& "$PSScriptRoot/Update-Protocol.ps1" -Flatc $Flatc -Check

Push-Location (Join-Path $repository 'core')
try {
    cargo check --locked --workspace --all-targets
    cargo test --locked --workspace
    cargo clippy --locked --workspace --all-targets -- -D warnings
    cargo fmt --all -- --check
    & $CargoDeny --locked check
} finally {
    Pop-Location
}

Push-Location (Join-Path $repository 'desktop')
try {
    dotnet build --configuration Release /warnaserror
    dotnet test --configuration Release --no-build
} finally {
    Pop-Location
}
