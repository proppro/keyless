# Optional local-only inference pack. The running app never downloads anything.
[CmdletBinding()]
param(
    [string]$Models = (Join-Path (Split-Path $PSScriptRoot -Parent) 'models'),
    [ValidateSet('All','Speech','Notes')] [string]$Component = 'All',
    [string]$Cache
)
$ErrorActionPreference = 'Stop'
$manifest = Get-Content (Join-Path (Split-Path $PSScriptRoot -Parent) 'precision.lock.json') -Raw | ConvertFrom-Json
$folder = Join-Path $Models 'precision'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
foreach ($entry in $manifest.PSObject.Properties) {
    $name = $entry.Name
    if ($Component -eq 'Speech' -and $name -eq 'writer.gguf') { continue }
    if ($Component -eq 'Notes' -and $name -in 'asr.gguf','mm.gguf') { continue }
    $dest = Join-Path $folder $name
    $hash = $entry.Value.sha256
    if ((Test-Path -LiteralPath $dest) -and (Get-FileHash -LiteralPath $dest).Hash -eq $hash) { continue }
    $part = "$dest.partial"
    Write-Host "Installing $name"
    if ($Cache) {
        Copy-Item -LiteralPath (Join-Path $Cache $name) -Destination $part -Force
    } else {
        curl.exe -fL --retry 3 --connect-timeout 30 -C - -o $part $entry.Value.url
        if ($LASTEXITCODE) { throw "Download interrupted. Re-run the same command to resume $name." }
    }
    if ((Get-FileHash -LiteralPath $part).Hash -ne $hash) {
        Remove-Item -LiteralPath $part
        throw "Invalid SHA-256 for $name. The installed file was left unchanged."
    }
    Move-Item -LiteralPath $part -Destination $dest -Force
}
Write-Host "Verified in $folder. Restart Keyless."
