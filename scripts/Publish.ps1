# Build the portable Windows x64 distribution. The application itself never downloads a model.
[CmdletBinding()]
param([switch]$Enhanced)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'Get-Models.ps1') -Enhanced:$Enhanced -WithSamples
    dotnet restore .\Keyless.slnx --locked-mode --nologo
    if ($LASTEXITCODE) { throw 'Locked restore failed.' }
    dotnet build .\Keyless.slnx -c Release --no-restore -warnaserror --nologo
    if ($LASTEXITCODE) { throw 'Build failed.' }
    dotnet test .\tests\Keyless.Tests -c Release --no-build --nologo
    if ($LASTEXITCODE) { throw 'Tests failed.' }

    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $name = "Keyless-v$version-win-x64"
    $output = Join-Path $root 'artifacts'
    if ($Enhanced) { $name = "Keyless-Enhanced-v$version-win-x64" }
    $bundle = Join-Path $output $name
    $archive = Join-Path $output "$name.zip"
    $stage = Join-Path $root ('.local/publish-' + [guid]::NewGuid().ToString('N'))
    New-Item -Path $stage -ItemType Directory -Force | Out-Null
    # Single-file builds need additional SDK tooling. Keep that restore separate from dev lockfiles.
    dotnet publish .\src\Keyless.App -c Release -r win-x64 --self-contained true -o $stage --nologo @(
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:NuGetLockFilePath=obj/portable.lock.json',
        '-p:DebugType=None', '-p:DebugSymbols=false'
    )
    if ($LASTEXITCODE) { throw 'Publish failed.' }
    Copy-Item -LiteralPath '.\THIRD-PARTY-NOTICES.md', '.\docs\快速开始.txt', '.\models.lock.json' -Destination $stage
    Copy-Item -LiteralPath '.\precision.lock.json' -Destination $stage
    $optional = New-Item -Path (Join-Path $stage 'scripts') -ItemType Directory -Force
    Copy-Item -LiteralPath '.\scripts\Install-Precision.ps1' -Destination $optional.FullName
    $notices = New-Item -Path (Join-Path $stage 'licenses') -ItemType Directory -Force
    Get-ChildItem -Path .\licenses\*.txt -File | Copy-Item -Destination $notices.FullName

    $manifest = Get-Content models.lock.json -Raw | ConvertFrom-Json
    if ($Enhanced) {
        foreach ($file in $manifest.enhanced.files) {
            $source = Join-Path $root ".local/$($manifest.enhanced.archive)/$($file.name)"
            $dest = Join-Path $stage "models/funasr/$($file.name)"
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
            [IO.File]::Copy($source, $dest)
        }
        Remove-Item -LiteralPath (Join-Path $stage 'models/model.int8.onnx'), (Join-Path $stage 'models/tokens.txt')
    }
    # A successful model load does not prove that CPU inference returns usable text.
    $probe = Join-Path $root 'tools/Keyless.Probe/bin/Release/net10.0-windows/win-x64/Keyless.Probe.exe'
    $reference = Join-Path $root ".local/$($manifest.archive.name)/test_wavs/zh.wav"
    & $probe --check-dictation "$stage/models" $reference
    if ($LASTEXITCODE) { throw 'Mandarin or silence verification failed.' }
    if ($Enhanced) {
        & $probe --check-math "$stage/models" ".local/$($manifest.enhanced.archive)/test_wavs/rag_math.wav"
        if ($LASTEXITCODE) { throw 'Enhanced recognition verification failed.' }
    }
    $exe = Join-Path $stage 'Keyless.exe'
    $check = Start-Process -FilePath $exe -ArgumentList '--self-test' -PassThru -WindowStyle Hidden
    if (!$check.WaitForExit(60000) -or $check.ExitCode -ne 0) { throw "Package self-test failed: $($check.ExitCode)" }

    # Archive only the files created by this build. Never include unrelated files from a previous extraction.
    New-Item -Path $output -ItemType Directory -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $temporaryZip = "$stage.zip"
    $level = if ([Enum]::IsDefined([IO.Compression.CompressionLevel], 'SmallestSize')) {
        [IO.Compression.CompressionLevel]::SmallestSize
    } else { [IO.Compression.CompressionLevel]::Optimal }
    # The int8 weights compress better with Optimal than SmallestSize on .NET 10.
    $zip = [IO.Compression.ZipFile]::Open($temporaryZip, [IO.Compression.ZipArchiveMode]::Create, [Text.Encoding]::UTF8)
    try {
        foreach ($item in Get-ChildItem -LiteralPath $stage -File -Recurse) {
            $entry = $item.FullName.Substring($stage.Length + 1).Replace('\', '/')
            $compression = if ($item.Extension -eq '.onnx') { [IO.Compression.CompressionLevel]::Optimal } else { $level }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.FullName, $entry, $compression) | Out-Null
        }
    } finally { $zip.Dispose() }
    $digest = (Get-FileHash -LiteralPath $temporaryZip -Algorithm SHA256).Hash.ToLowerInvariant()
    Move-Item -LiteralPath $temporaryZip -Destination $archive -Force
    [IO.File]::WriteAllText("$archive.sha256", "$digest  $name.zip" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    # A fresh build can reuse the verified staging tree instead of duplicating every model.
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path $resolvedStage -Parent) -ne (Join-Path $root '.local') -or
        (Split-Path $resolvedStage -Leaf) -notmatch '^publish-[0-9a-f]{32}$' -or
        (Resolve-Path -LiteralPath $output).Path -ne (Join-Path $root 'artifacts') -or
        $name -notmatch '^Keyless(-Enhanced)?-v[0-9.]+-win-x64$' -or
        (Get-Item -LiteralPath $output).LinkType -or (Get-Item -LiteralPath $stage).LinkType -or
        (Get-Item -LiteralPath (Join-Path $root '.local')).LinkType) {
        throw 'Unexpected package output path.'
    }
    if (!(Test-Path -LiteralPath $bundle)) {
        Move-Item -LiteralPath $resolvedStage -Destination $bundle
    } else {
        Get-ChildItem -LiteralPath $stage | Copy-Item -Destination $bundle -Recurse -Force
    }
    Write-Host "Portable app: $bundle\Keyless.exe"
    Write-Host "Release: $archive"
    Write-Host "SHA-256: $digest"
} finally {
    Pop-Location
}
