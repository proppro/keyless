# Build the portable Windows x64 distribution. The application itself never downloads a model.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'Get-Models.ps1')
    dotnet restore .\Keyless.slnx --locked-mode --nologo
    if ($LASTEXITCODE) { throw 'Locked restore failed.' }
    dotnet build .\Keyless.slnx -c Release --no-restore -warnaserror --nologo
    if ($LASTEXITCODE) { throw 'Build failed.' }
    dotnet test .\tests\Keyless.Tests -c Release --no-build --nologo
    if ($LASTEXITCODE) { throw 'Tests failed.' }

    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $name = "Keyless-v$version-win-x64"
    $output = Join-Path $root 'artifacts'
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
    $notices = New-Item -Path (Join-Path $stage 'licenses') -ItemType Directory -Force
    Get-ChildItem -Path .\licenses\*.txt -File | Copy-Item -Destination $notices.FullName

    $exe = Join-Path $stage 'Keyless.exe'
    $check = Start-Process -FilePath $exe -ArgumentList '--self-test' -PassThru -WindowStyle Hidden
    if (!$check.WaitForExit(60000) -or $check.ExitCode -ne 0) { throw "Package self-test failed: $($check.ExitCode)" }

    # Archive only the files created by this build. Never include unrelated files from a previous extraction.
    New-Item -Path $output -ItemType Directory -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $temporaryZip = "$stage.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $temporaryZip,
        [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
    $digest = (Get-FileHash -LiteralPath $temporaryZip -Algorithm SHA256).Hash.ToLowerInvariant()
    Move-Item -LiteralPath $temporaryZip -Destination $archive -Force
    [IO.File]::WriteAllText("$archive.sha256", "$digest  $name.zip" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    New-Item -Path $bundle -ItemType Directory -Force | Out-Null
    Get-ChildItem -LiteralPath $stage | Copy-Item -Destination $bundle -Recurse -Force
    Write-Host "Portable app: $bundle\Keyless.exe"
    Write-Host "Release: $archive"
    Write-Host "SHA-256: $digest"
} finally {
    Pop-Location
}
