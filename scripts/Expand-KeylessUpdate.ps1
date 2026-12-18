# Expand the update in a NEW folder. The original installation and settings remain untouched.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Previous,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $Previous).Path
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $dest) { throw 'Choose a new destination folder.' }
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'update.json') | ConvertFrom-Json
$baseExe = Join-Path $source 'Keyless.exe'
$delta = Join-Path $PSScriptRoot 'Keyless.delta'
function Assert-KeylessHash([string]$Path, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "SHA-256 mismatch. Check the original release and update package: $Path"
    }
}
Assert-KeylessHash $baseExe $manifest.Previous
Assert-KeylessHash $delta $manifest.Delta
New-Item -ItemType Directory -Path $dest -ErrorAction Stop | Out-Null
foreach ($item in $manifest.Files) {
    $name = [string]$item.Path
    if ($name -cmatch '^models/(model\.int8\.onnx|tokens\.txt|silero_vad\.onnx)$') {
        $from = Join-Path $source $name
    } elseif ($name -ceq 'models/punctuation.onnx' -or $name -match '^(licenses/)?[\p{L}0-9_.-]+\.(txt|md|json)$') {
        $from = Join-Path $PSScriptRoot "files/$name"
    } else { throw "Unexpected file in update: $name" }
    $to = Join-Path $dest $name
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to)) | Out-Null
    [IO.File]::Copy($from, $to)
    Assert-KeylessHash $to $item.Hash
}
$temporary = Join-Path $dest 'Keyless.tmp'
# Rebuild with bounded memory using only .NET streams. No native patch library or elevation.
$buffer = New-Object byte[] (1MB)
try {
    $original = [IO.File]::OpenRead($baseExe)
    $literals = [IO.File]::OpenRead($delta)
    $output = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    foreach ($part in $manifest.Parts) {
        $remaining = [long]$part.Count
        if ($remaining -le 0 -or $remaining -gt [long]$manifest.Size - $output.Position) {
            throw 'Invalid update length.'
        }
        if ($part.Offset -eq -1) {
            $reader = $literals
        } else {
            $reader = $original
            $reader.Position = [long]$part.Offset
        }
        while ($remaining -gt 0) {
            $length = $reader.Read($buffer, 0, [int][Math]::Min($remaining, [long]$buffer.Length))
            if (!$length) { throw 'Unexpected end of update input.' }
            $output.Write($buffer, 0, $length)
            $remaining -= $length
        }
    }
    if ($output.Position -ne $manifest.Size -or $literals.Position -ne $literals.Length) {
        throw 'Incomplete update data.'
    }
} finally {
    if ($output) { $output.Dispose() }
    if ($original) { $original.Dispose() }
    if ($literals) { $literals.Dispose() }
}
Assert-KeylessHash $temporary $manifest.Current
[IO.File]::Move($temporary, (Join-Path $dest 'Keyless.exe'))
Write-Host "Verified Keyless in $dest"
