[CmdletBinding()]
param(
    [ValidateSet('dev', 'test')][string]$Split = 'dev',
    [ValidateSet('zh', 'auto')][string]$Language = 'zh'
)
# Optional real-speech evaluation. Uses the official Google FLEURS Mandarin files, CC BY 4.0.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$cache = Join-Path $root '.local/fleurs'
$base = 'https://huggingface.co/datasets/google/fleurs/resolve/main/data/cmn_hans_cn'
$hashes = @{
    'dev.tsv'     = '6B4EFD804B543048FEB278DB06F3B58B5EA171CDD4BA072E328AD630CA25384B'
    'dev.tar.gz'  = '3BC33212D5974EEF7FEB04BC4792458D6CD7E14FF10A1A24772F3C45EA87A822'
    'test.tsv'    = '5734461648F816181D7DAB5FC79204B18C4B9BC2CD5138225B25C72D18385D21'
    'test.tar.gz' = '09D19AD18F5D7E91076880807E866CD16ABD924C7052B55F71CDAE91714FC166'
}
$Split = $Split.ToLowerInvariant()
New-Item -ItemType Directory -Path $cache -Force | Out-Null
foreach ($relative in @("$Split.tsv", "audio/$Split.tar.gz")) {
    $name = Split-Path $relative -Leaf
    $dest = Join-Path $cache $name
    if (!(Test-Path -LiteralPath $dest)) {
        Write-Host "Downloading $name"
        curl.exe --fail --silent --show-error --location --retry 3 --max-time 1800 "$base/$relative" -o "$dest.part"
        if ($LASTEXITCODE) { throw "Download failed: $name" }
        if ((Get-FileHash -LiteralPath "$dest.part").Hash -ne $hashes[$name]) { throw "Bad download: $name" }
        Move-Item -LiteralPath "$dest.part" -Destination $dest
    }
    if ((Get-FileHash -LiteralPath $dest).Hash -ne $hashes[$name]) { throw "Unexpected content: $dest" }
}
tar.exe -xf (Join-Path $cache "$Split.tar.gz") -C $cache
if ($LASTEXITCODE) { throw "Cannot extract $Split split." }
& (Join-Path $PSScriptRoot 'Get-Models.ps1')
dotnet run --project (Join-Path $root 'tools/Keyless.Probe') -c Release -- --fleurs (Join-Path $root 'models') $cache $Split $Language
if ($LASTEXITCODE) { throw "Benchmark failed." }
