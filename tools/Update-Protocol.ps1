param([string]$Flatc = 'flatc')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = Split-Path -Parent $PSScriptRoot
$version = & $Flatc --version
if ($version -ne 'flatc version 25.2.10') {
    throw "Expected flatc 25.2.10, found $version."
}

$schema = Join-Path $repository 'core/crates/texsync-ffi/schema/contract.fbs'
$rust = Join-Path $repository 'core/crates/texsync-ffi/src/generated'
& $Flatc --rust --gen-onefile -o $rust $schema
rustfmt --edition 2024 (Join-Path $rust 'contract_generated.rs')
