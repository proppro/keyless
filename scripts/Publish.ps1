[CmdletBinding(DefaultParameterSetName='Portable')]
param(
    [Parameter(ParameterSetName='Portable')][switch]$Unsigned,
    [Parameter(ParameterSetName='Test', Mandatory)][switch]$VerifyOnly,
    [Parameter(ParameterSetName='Cloud', Mandatory)][switch]$PrepareForSigning,
    [Parameter(ParameterSetName='Local')][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$SigningThumbprint,
    [Parameter(ParameterSetName='Local')][uri]$TimestampUrl,
    [Parameter(ParameterSetName='Local')][string]$SignTool = 'signtool.exe'
)
$ErrorActionPreference = 'Stop'
if ($PrepareForSigning -and ($env:GITHUB_ACTIONS -ne 'true' -or !$env:GITHUB_OUTPUT)) {
    throw 'Cloud signing preparation requires the GitHub release workflow.'
}
if ($SigningThumbprint) {
    if (!$TimestampUrl -or !$TimestampUrl.IsAbsoluteUri -or $TimestampUrl.Scheme -notin 'http','https') {
        throw 'Signing requires an RFC 3161 timestamp URL.'
    }
    $certificate = Get-ChildItem -LiteralPath 'Cert:\CurrentUser\My' -CodeSigningCert |
        Where-Object { $_.Thumbprint -eq $SigningThumbprint }
    if (!$certificate -or $certificate.Subject -eq $certificate.Issuer -or !$certificate.HasPrivateKey -or $certificate.NotAfter -lt (Get-Date)) {
        throw 'Select a valid code-signing certificate with its private key.'
    }
    $SignTool = (Get-Command $SignTool -CommandType Application -ErrorAction Stop).Source
} elseif ($TimestampUrl) {
    throw 'A timestamp URL requires a signing thumbprint.'
} elseif ($PSCmdlet.ParameterSetName -eq 'Local') {
    throw 'Local signing requires a certificate thumbprint and timestamp URL.'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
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
    if ($deps -notmatch 'Keyless\.Speech' -or $deps -notmatch 'sherpa') { throw 'Missing downloadable ASR runtime.' }
    # Verify both network-facing assemblies, including the endpoints embedded in UTF-16 constants.
    $assemblies = @('Keyless.dll','Keyless.Core.dll')
    foreach ($assembly in $assemblies) {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $root "$app/bin/Release/net10.0-windows/win-x64/$assembly"))
        $ascii = [Text.Encoding]::ASCII.GetString($bytes).Replace([string][char]0, '')
        if ($ascii -match '127\.0\.0\.1:8080|OpenAiSpeech|OnlinePolish|ReplayCapture') {
            throw "Unexpected provider or inference code in $assembly"
        }
        if ($assembly -eq 'Keyless.Core.dll' -and (!$ascii.Contains('https://api.openai.com/v1') -or !$ascii.Contains('chatgpt.tokens.use.direct') -or
            !$ascii.Contains('https://api.deepseek.com/chat/completions') -or !$ascii.Contains('qwen-audio-3.1-asr-flash-streaming') -or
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
    if ($VerifyOnly) { return }
    $kind = 'Portable'
    $stage = Join-Path $run $kind
    $flags = @('-p:DebugType=None', '-p:DebugSymbols=false', '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=false',
        '-p:PublishReadyToRun=true',
        '-p:NuGetLockFilePath=obj/Portable.publish.lock.json')
    # Let the ZIP handle compression. Keep assemblies file-backed for the runtime
    # so that startup does not allocate private copies of the WPF framework.
    dotnet publish $app -r win-x64 --self-contained true -c Release --nologo -o $stage @flags
    if ($LASTEXITCODE) { throw "Publish failed for $kind" }
    $exe = Join-Path $stage 'Keyless.exe'
    if (@(Get-ChildItem $stage -Force).Count -ne 1 -or !(Test-Path $exe)) { throw 'Expected a single executable.' }
    if ($PrepareForSigning) {
        "stage=$stage" >> $env:GITHUB_OUTPUT
        return
    }
    if ($SigningThumbprint) {
        & $SignTool sign /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 $exe
        if ($LASTEXITCODE) { throw "Signing failed: $kind" }
        & $SignTool verify /pa /all $exe
        if ($LASTEXITCODE) { throw "Signature check failed: $kind" }
        & "$PSScriptRoot/Complete-Package.ps1" -Stage $stage -SigningThumbprint $SigningThumbprint
    } else {
        & "$PSScriptRoot/Complete-Package.ps1" -Stage $stage -Unsigned
    }
} finally { Pop-Location }
