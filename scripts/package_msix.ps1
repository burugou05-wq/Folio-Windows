param(
    [ValidateSet("x64", "arm64")]
    [string]$Arch = "x64",
    [string]$Version = "1.0.3.0"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistRoot = Join-Path $RepoRoot "dist"
$SourceDir = Join-Path $DistRoot "Folio-win-$Arch"
$StagingDir = Join-Path $DistRoot "msix-staging-$Arch"
$ShortVer = ($Version -split '\.')[0..2] -join '.'
$OutMsix = Join-Path $DistRoot "Folio-v$ShortVer-win-$Arch-unsigned.msix"

if (-not (Test-Path $SourceDir)) {
    throw "Publish directory not found: $SourceDir. Run scripts/package.ps1 first."
}

$makeAppx = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\x64\\makeappx\.exe$" } |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $makeAppx) {
    $makeAppx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "\\x64\\makeappx\.exe$" } |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}

if (-not $makeAppx) {
    throw "makeappx.exe not found in NuGet cache or Windows Kits."
}

if (Test-Path $StagingDir) { Remove-Item $StagingDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $StagingDir | Out-Null
Copy-Item (Join-Path $SourceDir "*") $StagingDir -Recurse -Force

$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<Package
  xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
  xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
  xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
  IgnorableNamespaces="uap rescap">
  <Identity
    Name="FolioWindows.App"
    Publisher="CN=FolioContributors"
    Version="$Version"
    ProcessorArchitecture="$Arch" />
  <Properties>
    <DisplayName>Folio</DisplayName>
    <PublisherDisplayName>Folio Contributors</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources>
    <Resource Language="ja-JP" />
    <Resource Language="en-US" />
  </Resources>
  <Applications>
    <Application Id="App" Executable="Folio.Windows.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements
        DisplayName="Folio"
        Description="イラスト作品単位管理・鑑賞アプリ"
        BackgroundColor="transparent"
        Square150x150Logo="Assets\Square150x150Logo.png"
        Square44x44Logo="Assets\Square44x44Logo.png">
        <uap:DefaultTile Wide310x150Logo="Assets\Square150x150Logo.png" />
      </uap:VisualElements>
    </Application>
  </Applications>
  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
  </Capabilities>
</Package>
"@
Set-Content -Path (Join-Path $StagingDir "AppxManifest.xml") -Value $manifest -Encoding UTF8

if (Test-Path $OutMsix) { Remove-Item $OutMsix -Force }
& $makeAppx pack /d $StagingDir /p $OutMsix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

Write-Host "Generated UNSIGNED MSIX: $OutMsix"
Write-Host "NOTE: This MSIX is unsigned. Signing with a trusted code-signing certificate is required before installation."
