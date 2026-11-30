# Publishes Dist/RimLumen to Steam Workshop item 3839499092 through the Steamworks UGC API.
# Requires the Steam client running and signed in as the item owner; no steamcmd login or password is involved.
# Writes content, preview image and change note only; title, description, visibility and tags are left unchanged.
param(
    [Parameter(Mandatory)][string]$ChangeNoteFile,
    [ulong]$ItemId = 3839499092,
    [switch]$SkipPack
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$content = Join-Path $repoRoot 'Dist/RimLumen'
$preview = Join-Path $repoRoot 'About/Preview.png'
$project = Join-Path $PSScriptRoot 'WorkshopUpload/WorkshopUpload.csproj'

if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw 'Steam client is not running; start it and sign in first.' }
if (-not $SkipPack) {
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'pack-release.ps1')
    if ($LASTEXITCODE -ne 0) { throw "pack-release failed with exit code $LASTEXITCODE" }
}
if (Test-Path (Join-Path $content 'Source')) { throw "Dist/RimLumen contains Source/; refusing to upload a dev package." }

& dotnet run --project $project -c Release -- --app 294100 --item $ItemId --content $content --preview $preview --changenote-file $ChangeNoteFile
if ($LASTEXITCODE -ne 0) { throw "Workshop upload failed with exit code $LASTEXITCODE" }
