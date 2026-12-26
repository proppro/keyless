param([Parameter(Mandatory=$true)][string[]]$Files)
$ErrorActionPreference = 'Stop'
function Get-Percentile([double[]]$Samples, [double]$Fraction) {
    $sorted = @($Samples | Sort-Object)
    $index = ($sorted.Count - 1) * $Fraction
    $left = [int][Math]::Floor($index)
    $right = [int][Math]::Ceiling($index)
    return $sorted[$left] + ($index - $left) * ($sorted[$right] - $sorted[$left])
}
foreach ($file in $Files) {
    $rows = @(Get-Content -LiteralPath $file | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object iteration -gt 0)
    foreach ($group in ($rows | Group-Object profile)) {
        $byMetric = @{}
        foreach ($row in $group.Group) {
            $byRun = @{}
            foreach ($property in $row.data.PSObject.Properties) {
                $key = $property.Name -replace '\.0$', 'First' -replace '\.\d+$', 'Warm'
                $byRun[$key] += ,$property.Value
            }
            foreach ($key in $byRun.Keys) {
                # Weight independent processes equally. Each warm value is the median of one session.
                $byMetric[$key] += ,(Get-Percentile $byRun[$key] .5)
            }
        }
        foreach ($key in ($byMetric.Keys | Sort-Object)) {
            $samples = $byMetric[$key]
            [pscustomobject]@{
                Run = (Split-Path -Leaf (Split-Path (Split-Path $file)))
                Profile = $group.Name
                Metric = $key
                Count = $samples.Count
                Median = [Math]::Round((Get-Percentile $samples .50), 4)
                P95 = [Math]::Round((Get-Percentile $samples .95), 4)
                Min = [Math]::Round((Get-Percentile $samples 0), 4)
                Max = [Math]::Round((Get-Percentile $samples 1), 4)
            }
        }
    }
}
