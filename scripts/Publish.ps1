[CmdletBinding()]
param(
    [ValidatePattern('^[a-fA-F0-9]{40}$')][string]$SigningThumbprint,
    [uri]$TimestampUrl,
    [string]$SignTool = 'signtool.exe'
)
$ErrorActionPreference = 'Stop'
if ($SigningThumbprint) {
    if (!$TimestampUrl -or !$TimestampUrl.IsAbsoluteUri -or $TimestampUrl.Scheme -notin 'http','https') {
        throw 'Signing requires an RFC 3161 timestamp URL.'
    }
    $certificate = Get-ChildItem -LiteralPath 'Cert:\CurrentUser\My' -CodeSigningCert |
        Where-Object { $_.Thumbprint -eq $SigningThumbprint }
    if (!$certificate.HasPrivateKey -or $certificate.NotAfter -lt (Get-Date)) {
        throw 'Select a valid code-signing certificate with its private key.'
    }
    $SignTool = (Get-Command $SignTool -CommandType Application -ErrorAction Stop).Source
} elseif ($TimestampUrl) {
    throw 'A timestamp URL requires a signing thumbprint.'
} else {
    Write-Warning 'Unsigned local build. For distribution supply -SigningThumbprint and -TimestampUrl.'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $app = 'src/Keyless.Cloud'
    $probe = 'tools/Keyless.CloudProbe'
    $output = Join-Path $root 'artifacts/cloud'
    $run = Join-Path $root ('.local/api-' + [guid]::NewGuid().ToString('N'))
    New-Item -Path $output -ItemType Directory -Force | Out-Null
    New-Item -Path $run -ItemType Directory | Out-Null
    # Only restore the API client and its tests. Even the build does not need offline inference.
    foreach ($project in @($probe, 'tests/Keyless.Tests')) {
        dotnet restore $project --locked-mode --nologo
        if ($LASTEXITCODE) { throw "Restore failed for $project" }
    }
    dotnet test tests/Keyless.Tests --no-restore -c Release --nologo
    if ($LASTEXITCODE) { throw 'Core tests failed.' }
    dotnet build $probe --no-restore -c Release -warnaserror --nologo
    if ($LASTEXITCODE) { throw 'UI build failed.' }
    $deps = Get-Content "$app/bin/Release/net10.0-windows/win-x64/Keyless.deps.json" -Raw
    if ($deps -match 'Keyless\.Speech|onnx|sherpa|funasr') { throw 'Offline dependency in API app.' }
    # Verify both network-facing assemblies, including the endpoints embedded in UTF-16 constants.
    $assemblies = @('Keyless.dll','Keyless.Core.dll')
    foreach ($assembly in $assemblies) {
        $bytes = [IO.File]::ReadAllBytes("$app/bin/Release/net10.0-windows/win-x64/$assembly")
        $ascii = [Text.Encoding]::ASCII.GetString($bytes).Replace([string][char]0, '')
        if ($ascii -match 'api\.deepseek\.com|127\.0\.0\.1:8080|OpenAiSpeech|OnlinePolish|ReplayCapture|sherpa-onnx|onnxruntime') {
            throw "Unexpected provider or inference code in $assembly"
        }
        if ($assembly -eq 'Keyless.Core.dll' -and (!$ascii.Contains('https://api.openai.com/v1') -or !$ascii.Contains('chatgpt.tokens.use.direct') -or
            !$ascii.Contains('qwen-audio-3.1-asr-flash-message') -or
            !$ascii.Contains('.cn-beijing.maas.aliyuncs.com/api-ws/v1/inference'))) { throw 'Missing subscription or Qwen client.' }
    }
    $testExe = "$probe/bin/Release/net10.0-windows/win-x64/Keyless.CloudProbe.exe"
    & $testExe "$output/screens"
    if ($LASTEXITCODE) { throw 'API desktop checks failed.' }
    if ($env:GITHUB_ACTIONS -eq 'true') {
        & $testExe --idle
        if ($LASTEXITCODE) { throw 'Idle measurement failed.' }
        & $testExe --input
        if ($LASTEXITCODE) { throw 'Windows input checks failed.' }
    }
    $kind = 'Portable'
    $name = "Keyless v$version"
    $stage = Join-Path $run $kind
    $flags = @('-p:DebugType=None', '-p:DebugSymbols=false', '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=false',
        '-p:NuGetLockFilePath=obj/Portable.publish.lock.json')
    # Let the ZIP handle compression. Keep assemblies file-backed for the runtime
    # so that startup does not allocate private copies of the WPF framework.
    dotnet publish $app -r win-x64 --self-contained true -c Release --nologo -o $stage @flags
    if ($LASTEXITCODE) { throw "Publish failed for $kind" }
    $exe = Join-Path $stage 'Keyless.exe'
    if (@(Get-ChildItem $stage -Force).Count -ne 1 -or !(Test-Path $exe)) { throw 'Expected a single executable.' }
    if ($SigningThumbprint) {
        & $SignTool sign /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 $exe
        if ($LASTEXITCODE) { throw "Signing failed: $kind" }
        & $SignTool verify /pa /all $exe
        if ($LASTEXITCODE) { throw "Signature check failed: $kind" }
        $auth = Get-AuthenticodeSignature -LiteralPath $exe
        if ($auth.Status -ne 'Valid' -or $auth.SignerCertificate.Thumbprint -ne $SigningThumbprint -or !$auth.TimeStamperCertificate) {
            throw "Unexpected publisher or missing timestamp: $kind"
        }
    }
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
    Copy-Item -LiteralPath 'licenses/DotNet.txt','licenses/DotNet-Notices.txt','licenses/NAudio.txt' -Destination $licenses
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
    $allowed = @('Keyless.exe','千问听写使用说明.txt','licenses/DotNet.txt','licenses/DotNet-Notices.txt','licenses/NAudio.txt')
    if (@(Get-ChildItem $copy -Recurse -File).Count -ne $allowed.Count) { throw 'Unexpected files in package.' }
    foreach ($file in $allowed) {
        if ((Get-FileHash -LiteralPath (Join-Path $copy $file)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $stage $file)).Hash) {
            throw "Corrupt ZIP entry: $file"
        }
    }
    $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ("{0} EXE {1} bytes ZIP {2} bytes SHA256 {3}" -f $kind, (Get-Item $exe).Length, (Get-Item $zip).Length, $digest)
    Move-Item -LiteralPath $zip -Destination (Join-Path $output "$name.zip") -Force
    [IO.File]::WriteAllText((Join-Path $output "$name.zip.sha256"), "$digest  $name.zip" + [Environment]::NewLine, [Text.Encoding]::ASCII)
} finally { Pop-Location }
