# Optional NTFS file compression. Only the selected portable EXE and ASR model are touched.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Bundle,
    [switch]$Undo
)
$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $Bundle).Path
$exe = Get-Item -LiteralPath (Join-Path $dir 'Keyless.exe')
$weights = Get-Item -LiteralPath (Join-Path $dir 'models\model.int8.onnx')
if ($exe.VersionInfo.OriginalFilename -ne 'Keyless.dll' -or $exe.LinkType -or $weights.LinkType -or
    (Get-Item -LiteralPath $dir).LinkType -or $weights.Directory.LinkType) {
    throw 'Use a standalone Keyless portable folder without links.'
}
$lock = Get-Content -LiteralPath (Join-Path $dir 'models.lock.json') -Encoding utf8 -Raw | ConvertFrom-Json
$expected = ($lock.files | Where-Object name -eq 'model.int8.onnx').sha256
if ((Get-FileHash -LiteralPath $weights.FullName).Hash -ne $expected) { throw 'Model verification failed.' }
$compact = Join-Path ([Environment]::SystemDirectory) 'compact.exe'
foreach ($item in $weights, $exe) {
    $hash = (Get-FileHash -LiteralPath $item.FullName).Hash
    if ($Undo) { & $compact /U /EXE $item.FullName }
    else { & $compact /C /EXE:LZX $item.FullName }
    if ($LASTEXITCODE) { throw 'Compression failed. Check NTFS support and close Keyless first.' }
    if ((Get-FileHash -LiteralPath $item.FullName).Hash -ne $hash) { throw "Content changed: $($item.Name)" }
}
