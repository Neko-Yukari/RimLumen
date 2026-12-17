# Publishes Dist/RimLumen to its Steam Workshop item through the machine-wide steam-ugc CLI (Steamworks ISteamUGC,
# signed in as the running Steam client's user; no steamcmd). The item id comes from About/PublishedFileId.txt.
# Title, description and visibility are preserved; content, preview and change note are written.
param(
    [Parameter(Mandatory)][string]$ChangeNoteFile,
    [string]$SteamUgcDll = 'C:\Users\81004\tools\steam-ugc\bin\steam-ugc.dll',
    [string]$DotnetExe = '',
    [switch]$SkipPack,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$content = Join-Path $repoRoot 'Dist/RimLumen'

if (-not (Test-Path -LiteralPath $SteamUgcDll -PathType Leaf)) { throw "steam-ugc DLL not found at $SteamUgcDll" }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw 'Steam client is not running; start it and sign in first.' }
. (Join-Path $PSScriptRoot 'RimWorldPaths.ps1')
$DotnetExe = Resolve-RimWorldDotnet $DotnetExe (Resolve-RimWorldDir '')
if (-not $SkipPack) {
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'pack-release.ps1')
    if ($LASTEXITCODE -ne 0) { throw "pack-release failed with exit code $LASTEXITCODE" }
}
if (Test-Path (Join-Path $content 'Source')) { throw "Dist/RimLumen contains Source/; refusing to upload a dev package." }

$changeNote = (Get-Content -LiteralPath $ChangeNoteFile -Raw -Encoding utf8).Trim()
if ($changeNote.Length -eq 0) { throw 'change note is empty' }
$cliArgs = @($SteamUgcDll, 'publish', '--app-id', '294100', '--content', $content, '--pretty')
if ($DryRun) { $cliArgs += '--dry-run' }
$cliArgs += @('--change-note', $changeNote)
& $DotnetExe @cliArgs
if ($LASTEXITCODE -ne 0) { throw "Workshop upload failed with exit code $LASTEXITCODE" }
