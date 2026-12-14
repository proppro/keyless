[CmdletBinding()]
param([int]$Rate = 0)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dir = Join-Path $root ".local/speech-$Rate"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$voice = New-Object -ComObject SAPI.SpVoice
$chinese = $voice.GetVoices('Language=804')
if ($chinese.Count -eq 0) { throw 'No Mandarin SAPI voice is installed.' }
$voice.Voice = $chinese.Item(0)
$voice.Rate = $Rate
Write-Host $voice.Voice.GetDescription()
$i = 0
foreach ($phrase in (Get-Content -Encoding utf8 (Join-Path $root 'tests/fixtures/mandarin.txt'))) {
    $i++
    $stream = New-Object -ComObject SAPI.SpFileStream
    $stream.Format.Type = 18 # SAFT16kHz16BitMono
    $stream.Open((Join-Path $dir ('{0:00}.wav' -f $i)), 3, $false)
    try {
        $voice.AudioOutputStream = $stream
        $null = $voice.Speak($phrase)
    } finally {
        $stream.Close()
    }
}
Write-Host "Wrote $i synthetic samples to $dir"
