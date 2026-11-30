# Publishes Dist/RimLumen to its Steam Workshop item through the machine-wide steam-ugc CLI (Steamworks ISteamUGC,
# signed in as the running Steam client's user; no steamcmd). The item id comes from About/PublishedFileId.txt.
# Title, description and visibility are preserved; content, preview and change note are written.
param(
    [Parameter(Mandatory)][string]$ChangeNoteFile,
    [string]$SteamUgc = 'C:\Users\81004\tools\steam-ugc\steam-ugc.cmd',
    [switch]$SkipPack,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$content = Join-Path $repoRoot 'Dist/RimLumen'

if (-not (Test-Path $SteamUgc)) { throw "steam-ugc CLI not found at $SteamUgc" }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw 'Steam client is not running; start it and sign in first.' }
if (-not $SkipPack) {
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'pack-release.ps1')
    if ($LASTEXITCODE -ne 0) { throw "pack-release failed with exit code $LASTEXITCODE" }
}
if (Test-Path (Join-Path $content 'Source')) { throw "Dist/RimLumen contains Source/; refusing to upload a dev package." }

$changeNote = (Get-Content $ChangeNoteFile -Raw -Encoding utf8).Trim()
if ($changeNote.Length -eq 0) { throw 'change note is empty' }
$cliArgs = @('publish', '--app-id', '294100', '--content', $content, '--change-note', $changeNote, '--pretty')
if ($DryRun) { $cliArgs += '--dry-run' }
& $SteamUgc @cliArgs
if ($LASTEXITCODE -ne 0) { throw "Workshop upload failed with exit code $LASTEXITCODE" }
