[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory, ParameterSetName='Portable')][switch]$Unsigned,
    [Parameter(Mandatory, ParameterSetName='Local')][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$SigningThumbprint,
    [Parameter(Mandatory, ParameterSetName='Cloud')][ValidateNotNullOrEmpty()][string]$PublisherSubject
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    $stage = (Resolve-Path -LiteralPath $Stage).Path
    $run = Split-Path $stage -Parent
    $kind = 'Portable'
    $exe = Join-Path $stage 'Keyless.exe'
    if (@(Get-ChildItem -LiteralPath $stage -Force).Count -ne 1 -or !(Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw 'Expected a single Keyless.exe.'
    }
    $auth = Get-AuthenticodeSignature -LiteralPath $exe
    $cert = $auth.SignerCertificate
    if ($Unsigned) {
        if ($auth.Status -ne 'NotSigned') { throw "Expected unsigned executable. Actual status $($auth.Status)." }
    } elseif ($auth.Status -ne 'Valid' -or !$cert -or !$auth.TimeStamperCertificate -or $cert.Subject -eq $cert.Issuer -or
        ($SigningThumbprint -and $cert.Thumbprint -ne $SigningThumbprint) -or
        ($PublisherSubject -and $cert.Subject -ne $PublisherSubject)) {
        throw 'Release blocked. Missing trusted publisher signature, expected identity or timestamp.'
    }
    $testedHash = (Get-FileHash -LiteralPath $exe).Hash
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $name = "Keyless v$version"
    $output = Join-Path $root 'artifacts/cloud'
    $check = Start-Process -WindowStyle Hidden -FilePath $exe -ArgumentList '--self-test' -PassThru
    if (!$check.WaitForExit(45000) -or $check.ExitCode -ne 0) { throw "Package failed to start: $kind" }
    if ($env:GITHUB_ACTIONS -eq 'true') {
        # Fresh Windows runner, no API configuration. Measure first-run idle with the actual shell and tray.
        $process = Start-Process -FilePath $exe -PassThru
        try {
            if (!$process.WaitForInputIdle(15000)) { throw 'Window did not become idle' }
            Start-Sleep -Seconds 3
            $process.Refresh()
            if ($process.HasExited -or !$process.MainWindowHandle) { throw 'No main window' }
            Write-Host ("Idle {0}: working set {1} bytes, private bytes {2}" -f $kind, $process.WorkingSet64, $process.PrivateMemorySize64)
        } finally {
            if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
    }
    $licenses = New-Item -Path (Join-Path $stage 'licenses') -ItemType Directory
    Copy-Item -LiteralPath 'licenses/DotNet.txt','licenses/DotNet-Notices.txt','licenses/NAudio.txt','licenses/Sherpa-ONNX.txt','licenses/ONNX-Runtime.txt','licenses/ONNX-Runtime-Notices.txt','licenses/Silero-VAD.txt','licenses/FunASR-Model.txt' -Destination $licenses
    Copy-Item -LiteralPath 'docs/千问听写使用说明.txt' -Destination $stage
    $zip = Join-Path $run "$name.zip"
    # Standard Deflate keeps Explorer compatibility and the EXE file-backed.
    # 7-Zip is available on hosted Windows runners, optional on developer PCs.
    $sevenZip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
    if (Test-Path -LiteralPath $sevenZip -PathType Leaf) {
        Push-Location $stage
        try {
            & $sevenZip a -tzip -mm=Deflate -mx=9 -mfb=258 -mpass=3 -mcu=on -bso0 -bsp0 $zip '.\*'
            if ($LASTEXITCODE) { throw 'ZIP compression failed.' }
        } finally { Pop-Location }
    } else {
        [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
    }
    # Verify the ZIP exactly as a user receives it, including the Unicode instruction file.
    $copy = Join-Path $run "extracted-$kind"
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $copy)
    $allowed = @('Keyless.exe','千问听写使用说明.txt','licenses/DotNet.txt','licenses/DotNet-Notices.txt','licenses/NAudio.txt','licenses/Sherpa-ONNX.txt','licenses/ONNX-Runtime.txt','licenses/ONNX-Runtime-Notices.txt','licenses/Silero-VAD.txt','licenses/FunASR-Model.txt')
    if (@(Get-ChildItem $copy -Recurse -File).Count -ne $allowed.Count) { throw 'Unexpected files in package.' }
    foreach ($file in $allowed) {
        if ((Get-FileHash -LiteralPath (Join-Path $copy $file)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $stage $file)).Hash) {
            throw "Corrupt ZIP entry: $file"
        }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $copy 'Keyless.exe')).Hash -ne $testedHash) {
        throw 'ZIP does not contain the tested executable.'
    }
    $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ("{0} EXE {1} bytes ZIP {2} bytes SHA256 {3}" -f $kind, (Get-Item $exe).Length, (Get-Item $zip).Length, $digest)
    Move-Item -LiteralPath $zip -Destination (Join-Path $output "$name.zip") -Force
    [IO.File]::WriteAllText((Join-Path $output "$name.zip.sha256"), "$digest  $name.zip" + [Environment]::NewLine, [Text.Encoding]::ASCII)
} finally { Pop-Location }
