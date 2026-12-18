[CmdletBinding()]
param([int]$Rate = 0, [switch]$Notes)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dir = Join-Path $root ".local/speech-$Rate"
if ($Notes) { $dir = Join-Path $root ".local/notes-$Rate" }
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$voice = New-Object -ComObject SAPI.SpVoice
$chinese = $voice.GetVoices('Language=804')
if ($chinese.Count -eq 0) { throw 'No Mandarin SAPI voice is installed.' }
$voice.Voice = $chinese.Item(0)
$voice.Rate = $Rate
Write-Host $voice.Voice.GetDescription()
$i = 0
$phrases = Get-Content -Encoding utf8 (Join-Path $root 'tests/fixtures/mandarin.txt')
if ($Notes) {
    $rows = Get-Content -Encoding utf8 (Join-Path $root 'tests/fixtures/mixed.tsv'), (Join-Path $root 'tests/fixtures/notes.tsv')
    [IO.File]::WriteAllLines((Join-Path $dir 'notes.tsv'), [string[]]$rows, [Text.UTF8Encoding]::new($false))
    $phrases = $rows | ForEach-Object { $_.Split("`t")[1] }
}
foreach ($phrase in $phrases) {
    $i++
    $stream = New-Object -ComObject SAPI.SpFileStream
    $stream.Format.Type = 18 # SAFT16kHz16BitMono
    $file = if ($Notes) { $rows[$i - 1].Split("`t")[0] } else { '{0:00}.wav' -f $i }
    $stream.Open((Join-Path $dir $file), 3, $false)
    try {
        $voice.AudioOutputStream = $stream
        $null = $voice.Speak($phrase)
    } finally {
        $stream.Close()
    }
}
Write-Host "Wrote $i synthetic samples to $dir"
