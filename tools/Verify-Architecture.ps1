# Verify the allowlist from AGENTS.md independently of the Cargo cycle check.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = Split-Path -Parent $PSScriptRoot

$allowed = @{
    'texsync-ir' = @()
    'texsync-sync' = @('texsync-ir')
    'texsync-pkg' = @()
    'texsync-layout' = @('texsync-ir', 'texsync-pkg')
    'texsync-io' = @('texsync-ir', 'texsync-pkg')
    'texsync-ffi' = @('texsync-ir', 'texsync-sync', 'texsync-layout', 'texsync-io')
}
$manifest = Join-Path $repository 'core/Cargo.toml'
$metadata = cargo metadata --manifest-path $manifest --locked --format-version 1 --no-deps |
    ConvertFrom-Json
$members = @($metadata.packages | Where-Object { $_.id -in $metadata.workspace_members })
if (Compare-Object @($allowed.Keys | Sort-Object) @($members.name | Sort-Object)) {
    throw 'The workspace must contain exactly the crates in AGENTS.md.'
}

foreach ($crate in $members) {
    foreach ($dependency in $crate.dependencies) {
        if (($null -ne $dependency.path -or $dependency.name -in $allowed.Keys) -and
            ($dependency.name -notin $allowed[$crate.name] -or
                $dependency.path -ne (Join-Path $repository "core/crates/$($dependency.name)"))) {
            throw "Forbidden dependency: $($crate.name) -> $($dependency.name)."
        }
    }
}

$appFolder = Join-Path $repository 'desktop/TeXSync.App'
$interopFolder = Join-Path $repository 'desktop/TeXSync.Interop'
$appManifest = [xml](Get-Content -Raw (Join-Path $appFolder 'TeXSync.App.csproj'))
$interopManifest = [xml](Get-Content -Raw (Join-Path $interopFolder 'TeXSync.Interop.csproj'))
$references = @($appManifest.SelectNodes('/Project/ItemGroup/ProjectReference') |
    ForEach-Object { [IO.Path]::GetFullPath($_.Include, $appFolder) })
if ($references.Count -ne 1 -or $references[0] -ne (Join-Path $interopFolder 'TeXSync.Interop.csproj') -or
    $interopManifest.SelectNodes('/Project/ItemGroup/ProjectReference').Count -ne 0) {
    throw 'TeXSync.App may reference only TeXSync.Interop, which has no project references.'
}

Write-Host 'The Rust and .NET project dependencies match AGENTS.md.'
