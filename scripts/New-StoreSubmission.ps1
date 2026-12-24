[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory,ParameterSetName='Check')][switch]$CheckOnly,
    [Parameter(Mandatory,ParameterSetName='Submit')][ValidateNotNullOrEmpty()][string]$IdentityName,
    [Parameter(Mandatory,ParameterSetName='Submit')][ValidateNotNullOrEmpty()][string]$Publisher,
    [Parameter(Mandatory,ParameterSetName='Submit')][ValidateNotNullOrEmpty()][string]$PublisherDisplayName,
    [string]$MakeAppx = 'makeappx.exe'
)
$ErrorActionPreference = 'Stop'
$tool = (Get-Command $MakeAppx -CommandType Application -ErrorAction Stop).Source
if ($CheckOnly) {
    $IdentityName = 'Keyless.ValidationOnly'
    $Publisher = 'CN=ValidationOnly'
    $PublisherDisplayName = 'Validation only'
}
$root = (Resolve-Path "$PSScriptRoot/..").Path
$temp = [IO.Directory]::CreateTempSubdirectory('KeylessStore-')
Push-Location $root
try {
    $stage = New-Item -Type Directory -Path "$temp/app"
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid application version' }
    dotnet publish src/Keyless.Cloud -r win-x64 --self-contained true -c Release -o $stage --nologo `
        -p:DebugType=None -p:DebugSymbols=false -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:NuGetLockFilePath=obj/Store.publish.lock.json
    if ($LASTEXITCODE -or !(Test-Path "$stage/Keyless.exe")) { throw 'Publish failed' }
    $licenses = New-Item -Type Directory -Path "$stage/licenses"
    Copy-Item -LiteralPath 'licenses/DotNet.txt','licenses/DotNet-Notices.txt','licenses/NAudio.txt' -Destination $licenses
    Copy-Item 'src/Keyless.Cloud/Icons/LICENSE.txt' "$licenses/LobeIcons.txt"
    $assets = New-Item -Type Directory -Path "$stage/Assets"
    Add-Type -AssemblyName System.Drawing
    $icon = [Drawing.Icon]::new("$root/src/Keyless.App/Assets/Keyless.ico",256,256)
    $bitmap = $icon.ToBitmap()
    try {
        foreach ($size in 44,50,150) {
            $image = [Drawing.Bitmap]::new($bitmap,$size,$size)
            try { $image.Save("$assets/Logo$size.png",[Drawing.Imaging.ImageFormat]::Png) }
            finally { $image.Dispose() }
        }
    } finally { $bitmap.Dispose(); $icon.Dispose() }
    [xml]$manifest = @'
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="" Publisher="" Version="" ProcessorArchitecture="x64"/>
  <Properties>
    <DisplayName>Keyless</DisplayName>
    <PublisherDisplayName />
    <Logo>Assets\Logo50.png</Logo>
  </Properties>
  <Resources><Resource Language="zh-CN"/></Resources>
  <Dependencies><TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0"/></Dependencies>
  <Applications>
    <Application Id="Keyless" Executable="Keyless.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="Keyless" Description="语音听写与智能整理" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Logo150.png" Square44x44Logo="Assets\Logo44.png"/>
    </Application>
  </Applications>
  <Capabilities>
    <rescap:Capability Name="runFullTrust"/>
    <DeviceCapability Name="microphone"/>
  </Capabilities>
</Package>
'@
    $manifest.Package.Identity.SetAttribute('Name',$IdentityName)
    $manifest.Package.Identity.SetAttribute('Publisher',$Publisher)
    $manifest.Package.Identity.SetAttribute('Version',"$version.0")
    $manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
    $manifest.Save("$stage/AppxManifest.xml")
    $bundle = New-Item -Type Directory -Path "$temp/upload"
    & $tool pack /d $stage /p "$bundle/Keyless.msix" /o
    if ($LASTEXITCODE) { throw 'Windows SDK rejected the package' }
    if ($CheckOnly) { Write-Host 'Package validated. No distribution files retained.'; return }
    # Store ingestion only. Never publish this archive as a GitHub Release asset.
    $directory = New-Item -Type Directory -Force -Path "$root/.local/store-submissions"
    $output = "$directory/Keyless-$version.msixupload"
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$output,[IO.Compression.CompressionLevel]::NoCompression,$false)
    Write-Host "Partner Center submission only: $output"
} finally {
    Pop-Location
    if ($temp.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $temp.Name.StartsWith('KeylessStore-')) {
        Remove-Item -LiteralPath $temp.FullName -Recurse -Force
    }
}
