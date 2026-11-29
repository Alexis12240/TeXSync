param(
    [string]$Flatc = 'flatc',
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = Split-Path -Parent $PSScriptRoot
$version = & $Flatc --version
if ($version -ne 'flatc version 25.2.10') {
    throw "Expected flatc 25.2.10, found $version."
}

$schema = Join-Path $repository 'core/crates/texsync-ffi/schema/contract.fbs'
$rust = Join-Path $repository 'core/crates/texsync-ffi/src/generated'
$destination = $rust
if ($Check) {
    $destination = Join-Path $repository 'core/target/protocol-check'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
}
& $Flatc --rust --gen-onefile -o $destination $schema
$generated = Join-Path $destination 'contract_generated.rs'
rustfmt --edition 2024 $generated

if ($Check) {
    $tracked = Join-Path $rust 'contract_generated.rs'
    $actual = [IO.File]::ReadAllText($generated).Replace("`r`n", "`n")
    $expected = [IO.File]::ReadAllText($tracked).Replace("`r`n", "`n")
    if ($actual -cne $expected) {
        throw 'The Rust protocol is out of date. Run tools/Update-Protocol.ps1.'
    }
}
