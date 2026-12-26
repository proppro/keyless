# Windows only. The test process uses disposable synthetic profiles and offscreen windows.
[CmdletBinding()]
param(
    [string]$OutputPath,
    [ValidateRange(1,500)][int]$Runs = 11,
    [ValidateRange(0,10000)][int]$StressCycles = 0,
    [switch]$Screens,
    [string]$Package,
    [string]$ReferenceProbe,
    [string]$ReferencePackage
)
$ErrorActionPreference = 'Stop'
if (!$OutputPath) {
    $OutputPath = Join-Path $PSScriptRoot ("../artifacts/metrics-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if (Test-Path -LiteralPath $dest) { throw 'Specify a new results directory.' }
if ($ReferenceProbe -or $ReferencePackage) {
    if (!$Package -or !$ReferenceProbe -or !$ReferencePackage) {
        throw 'Paired measurements require Package, ReferenceProbe and ReferencePackage.'
    }
    $ReferenceProbe = (Resolve-Path -LiteralPath $ReferenceProbe).Path
    $ReferencePackage = (Resolve-Path -LiteralPath $ReferencePackage).Path
}
if ($Package) { $Package = (Resolve-Path -LiteralPath $Package).Path }
[System.IO.Directory]::CreateDirectory($dest) | Out-Null
$previous = $env:KEYLESS_PROBE_1X
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:KEYLESS_PROBE_1X = '1'
    $project = 'tools/Keyless.CloudProbe'
    $probe = "$project/bin/Release/net10.0-windows/win-x64/Keyless.CloudProbe.exe"
    dotnet restore $project --locked-mode --nologo
    if ($LASTEXITCODE) { throw 'Restore failed.' }
    dotnet build $project -c Release --no-restore -warnaserror --nologo
    if ($LASTEXITCODE) { throw 'Build failed.' }
    if ($Screens) {
        & $probe "$dest/screens" | Tee-Object -FilePath "$dest/ui.log"
        if ($LASTEXITCODE) { throw 'UI checks failed.' }
    }
    if ($ReferenceProbe) {
        $parameters = @('--compare-packaged', "$dest/pair", $Runs, $Package, $ReferenceProbe, $ReferencePackage)
        $files = @("$dest/pair/control/metrics/results.jsonl", "$dest/pair/optimized/metrics/results.jsonl")
    } else {
        $parameters = @('--measure', "$dest/metrics", $Runs)
        if ($Package) { $parameters = @('--measure-packaged', "$dest/metrics", $Runs, $Package) }
        $files = @("$dest/metrics/results.jsonl")
    }
    & $probe @parameters | Tee-Object -FilePath "$dest/measure.log"
    if ($LASTEXITCODE) { throw 'Desktop measurement failed.' }
    $csvOptions = @{ LiteralPath = "$dest/summary.csv"; Encoding = 'UTF8' }
    if ($PSVersionTable.PSVersion.Major -lt 6) { $csvOptions.NoTypeInformation = $true }
    & "$PSScriptRoot/Measure-Summary.ps1" -Files $files | Export-Csv @csvOptions
    if ($StressCycles -gt 0) {
        & $probe --stress $StressCycles | Tee-Object -FilePath "$dest/stress.log"
        if ($LASTEXITCODE) { throw 'Stress test failed.' }
    }
    Write-Output "Results saved to $dest"
} finally {
    Pop-Location
    $env:KEYLESS_PROBE_1X = $previous
}
