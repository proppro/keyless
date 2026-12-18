# Offline round-trip and error checks. Synthetic byte arrays are never executed.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$dir = Join-Path (Split-Path $PSScriptRoot -Parent) ('.local/update-test-' + [guid]::NewGuid().ToString('N'))
$old = Join-Path $dir 'v1'
$new = Join-Path $dir 'v2'
$expanded = Join-Path $dir 'update'
$zip = Join-Path $dir 'delta.zip'
$random = [Random]::new(42)
$bytes = New-Object byte[] (512KB)
$random.NextBytes($bytes)
foreach ($folder in $old, $new) {
    [IO.Directory]::CreateDirectory((Join-Path $folder 'models')) | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $folder 'models/tokens.txt'), [byte[]](7,8,9))
}
[IO.File]::WriteAllBytes((Join-Path $new 'models/punctuation.onnx'), [byte[]](1,2,3))
$oldFile = Join-Path $old 'Keyless.exe'
$newFile = Join-Path $new 'Keyless.exe'
[IO.File]::WriteAllBytes($oldFile, $bytes)
$before = (Get-FileHash -LiteralPath $oldFile).Hash
# Different prefix, length, internal bytes and suffix. Most of the file still matches.
$changed = New-Object byte[] ($bytes.Length + 30)
[Array]::Copy($bytes, 0, $changed, 19, $bytes.Length)
$changed[190000] = $changed[190000] -bxor 1
[IO.File]::WriteAllBytes($newFile, $changed)
[IO.File]::WriteAllText((Join-Path $new 'notice.txt'), 'Example')
& (Join-Path $PSScriptRoot 'New-KeylessUpdate.ps1') -Previous $old -Current $new -OutputZip $zip | Out-Null
if ((Get-Item -LiteralPath $zip).Length -ge 16KB) { throw 'Missing block reuse.' }
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $expanded)
$apply = Join-Path $expanded 'Expand-KeylessUpdate.ps1'
$result = Join-Path $dir 'result'
& $apply -Previous $old -Destination $result
foreach ($name in 'Keyless.exe','models/tokens.txt','models/punctuation.onnx','notice.txt') {
    if ((Get-FileHash -LiteralPath (Join-Path $result $name)).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $new $name)).Hash) { throw "Wrong output: $name" }
}
function Assert-UpdateRejected([string]$From, [string]$To, [string]$Expected) {
    try { & $apply -Previous $From -Destination $To }
    catch {
        if ($_.Exception.Message -notlike $Expected) { throw }
        return
    }
    throw 'Accepted invalid update.'
}
Assert-UpdateRejected $old $result '*new destination*'
Assert-UpdateRejected $new (Join-Path $dir 'wrong-base') '*mismatch*'
[IO.File]::AppendAllText((Join-Path $expanded 'Keyless.delta'), 'x')
Assert-UpdateRejected $old (Join-Path $dir 'bad-patch') '*mismatch*'
if ((Get-FileHash -LiteralPath $oldFile).Hash -ne $before) { throw 'Original file changed.' }
Write-Host 'Update checks passed.'
