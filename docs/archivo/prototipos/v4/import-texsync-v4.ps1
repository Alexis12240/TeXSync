param(
    [Parameter(Mandatory=$true)] [string] $ZipPath,
    [string] $RepoPath = (Get-Location).Path
)
$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path -LiteralPath $ZipPath).Path
$expectedHash = '7E09475055327AFC7BAA5EEA58D11D234369446B6DD8ECB61C091C9F106C79CD'
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expectedHash) { throw 'ZIP checksum does not match the reviewed package.' }
function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "Git command failed: $($args -join ' ')" }
}
Push-Location -LiteralPath $RepoPath
try {
    $root = (Invoke-Git rev-parse --show-toplevel | Select-Object -First 1).Trim()
    Set-Location -LiteralPath $root
    $origin = (Invoke-Git remote get-url origin | Select-Object -First 1).Trim()
    if ($origin -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)Alexis12240/TeXSync(\.git)?/?$') { throw "Unexpected origin: $origin" }
    if (Invoke-Git status --porcelain) { throw 'Working tree is not clean. Commit or stash local changes first.' }
    Invoke-Git fetch origin
    $main = (Invoke-Git rev-parse origin/main | Select-Object -First 1).Trim()
    $remoteBranch = (Invoke-Git rev-parse origin/v4/modular-core | Select-Object -First 1).Trim()
    if ($main -ne $remoteBranch) { throw 'Remote branch is no longer identical to main. Review before importing.' }
    & git show-ref --verify --quiet refs/heads/v4/modular-core
    if ($LASTEXITCODE -eq 0) {
        $localBranch = (Invoke-Git rev-parse v4/modular-core | Select-Object -First 1).Trim()
        if ($localBranch -ne $remoteBranch) { throw 'Local branch differs from the remote. Review before importing.' }
        Invoke-Git switch v4/modular-core
    } elseif ($LASTEXITCODE -eq 1) {
        Invoke-Git switch --track -c v4/modular-core origin/v4/modular-core
    } else { throw 'Could not check the local branch.' }
    Expand-Archive -LiteralPath $zip -DestinationPath $root -Force
    Invoke-Git add -- core/ ui/ docs/adr/ADR-0024-arquitectura-v4-flutter-rust.md README_V4.md
    Invoke-Git diff --cached --stat
    $message = 'feat(v4): inicializa n' + [char]0x00FA + 'cleo modular Rust 2024 y shell Flutter Material 3'
    Invoke-Git commit -m $message
    Invoke-Git push -u origin v4/modular-core
    Invoke-Git log -1 --oneline
} finally { Pop-Location }
