[CmdletBinding()]
param([switch]$WithSamples, [switch]$Enhanced)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$models = Join-Path $root 'models'
$cache = Join-Path $root '.local'
$manifest = Get-Content (Join-Path $root 'models.lock.json') -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force -Path $models, $cache | Out-Null

function Test-KeylessFile([string]$Path, [string]$Hash) {
    return ((Test-Path -LiteralPath $Path -PathType Leaf) -and
        ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Hash))
}
function Get-KeylessFile([string]$Name, [string]$Path, [string]$Hash, [string]$BaseUrl = $manifest.baseUrl) {
    if (Test-KeylessFile $Path $Hash) { return }
    $temp = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        Write-Host "Downloading $Name"
        curl.exe --fail --location --silent --show-error --retry 3 --connect-timeout 30 --max-time 1200 --output $temp ($BaseUrl + $Name)
        if ($LASTEXITCODE -ne 0 -or !(Test-KeylessFile $temp $Hash)) {
            throw "Download or SHA-256 verification failed for $Name."
        }
        Move-Item -LiteralPath $temp -Destination $Path -Force
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
}

$folder = $manifest.archive.name
$members = @()
foreach ($entry in $manifest.files) {
    $dest = Join-Path $models $entry.name
    if (Test-KeylessFile $dest $entry.sha256) { continue }
    if ($entry.inArchive) { $members += "$folder/$($entry.name)" }
    else { Get-KeylessFile $entry.name $dest $entry.sha256 }
}
if ($WithSamples) { $members += "$folder/test_wavs" }
if ($members.Count -gt 0) {
    $archive = Join-Path $cache 'sensevoice.tar.bz2'
    Get-KeylessFile "$folder.tar.bz2" $archive $manifest.archive.sha256
    tar.exe -xf $archive -C $cache @members
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract the verified model archive.' }
    foreach ($entry in $manifest.files) {
        if ($members -notcontains "$folder/$($entry.name)") { continue }
        $source = Join-Path (Join-Path $cache $folder) $entry.name
        if (!(Test-KeylessFile $source $entry.sha256)) { throw "Invalid model file $source" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $models $entry.name) -Force
    }
}
$punct = $manifest.punctuation
$dest = Join-Path $models 'punctuation.onnx'
if (!(Test-KeylessFile $dest $punct.fileSha256)) {
    $archive = Join-Path $cache 'punctuation.tar.bz2'
    Get-KeylessFile "$($punct.archive).tar.bz2" $archive $punct.sha256 'https://github.com/k2-fsa/sherpa-onnx/releases/download/punctuation-models/'
    $member = "$($punct.archive)/model.int8.onnx"
    tar.exe -xf $archive -C $cache $member
    $source = Join-Path $cache $member
    if ($LASTEXITCODE -ne 0 -or !(Test-KeylessFile $source $punct.fileSha256)) { throw 'Invalid punctuation model.' }
    Copy-Item -LiteralPath $source -Destination $dest -Force
}
if ($Enhanced) {
    $nano = $manifest.enhanced
    $archive = Join-Path $cache 'funasr.tar.bz2'
    Get-KeylessFile "$($nano.archive).tar.bz2" $archive $nano.sha256
    $members = @($nano.files | ForEach-Object { "$($nano.archive)/$($_.name)" })
    if ($WithSamples) { $members += "$($nano.archive)/test_wavs/rag_math.wav" }
    tar.exe -xf $archive -C $cache @members
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract Fun-ASR-Nano.' }
    foreach ($file in $nano.files) {
        $source = Join-Path $cache "$($nano.archive)/$($file.name)"
        if ($file.name -eq 'encoder_adaptor.int8.onnx') {
            if (!(Test-KeylessFile $source $file.sourceSha256)) { throw "Unexpected upstream encoder." }
            if (-not ('EncoderCompatibility' -as [type])) {
                Add-Type -Path (Join-Path $PSScriptRoot 'EncoderCompatibility.cs')
            }
            $converted = "$source.$([Guid]::NewGuid().ToString('N')).tmp"
            try {
                [EncoderCompatibility]::ConvertFile($source, $converted)
                if (!(Test-KeylessFile $converted $file.sha256)) { throw 'Encoder conversion failed.' }
                Move-Item -LiteralPath $converted -Destination $source -Force
            } finally {
                if (Test-Path -LiteralPath $converted) { Remove-Item -LiteralPath $converted }
            }
        }
        if (!(Test-KeylessFile $source $file.sha256)) { throw "Bad Fun-ASR-Nano file: $source" }
    }
}
Write-Host "Verified offline models in $models"
