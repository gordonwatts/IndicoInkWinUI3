param([ValidateSet('x64', 'arm64')][string]$Architecture = 'x64')

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_EVENT_NAME -ne 'release') { throw 'MSIX packaging requires a published GitHub release.' }
$releaseEvent = Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json
if ($releaseEvent.action -ne 'published') { throw 'Expected a published release.' }
$version = & "$PSScriptRoot/Get-MsixVersion.ps1" -Tag $releaseEvent.release.tag_name

$repo = Split-Path $PSScriptRoot
$out = Join-Path $repo 'artifacts'
$portable = Join-Path $out "IndicoInk-$Architecture"
& "$PSScriptRoot/Assert-PackageLayout.ps1" -Directory $portable -Architecture $Architecture
# Stage independently so a later portable ZIP never inherits the manifest or branding.
$stage = [IO.Directory]::CreateTempSubdirectory('IndicoInk-stage-')
try {
    $publish = Join-Path $stage.FullName 'package'
    Copy-Item -LiteralPath $portable -Destination $publish -Recurse
    # WinUI loads the default resource index by this name when Windows activates the installed app.
    Copy-Item -LiteralPath "$publish/IndicoInk.pri" -Destination "$publish/resources.pri" -Force
    $brand=New-Item -ItemType Directory -Force "$publish/Brand"
    Add-Type -AssemblyName System.Drawing
    $ico=[Drawing.Icon]::new("$repo/src/IndicoInk/Assets/indicoink.ico",256,256)
    $bitmap=$ico.ToBitmap()
    try {
        foreach($entry in @{PackageLogo=50;Tile=150;Icon=44}.GetEnumerator()){
            $resized=[Drawing.Bitmap]::new($bitmap,$entry.Value,$entry.Value)
            try {$resized.Save((Join-Path $brand.FullName ($entry.Key+'.png')),[Drawing.Imaging.ImageFormat]::Png)}
            finally {$resized.Dispose()}
        }
    } finally {$bitmap.Dispose();$ico.Dispose()}

    [xml]$manifest = Get-Content -Raw "$repo/packaging/AppxManifest.xml"
    $manifest.Package.Identity.Version = $version
    $manifest.Package.Identity.ProcessorArchitecture = $Architecture
    $manifest.Save("$publish/AppxManifest.xml")
    & "$PSScriptRoot/Assert-PackageLayout.ps1" -Directory $publish -Architecture $Architecture -Msix
    $kits = Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' 'KitsRoot10' -ErrorAction SilentlyContinue
    $tool = if ($kits) {
        Get-ChildItem "$kits/bin/*/x64/makeappx.exe" | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    }
    if (!$tool) {
        $sdk = Get-Command makeappx.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($sdk) { $tool = Get-Item -LiteralPath $sdk.Source }
    }
    if (!$tool) { throw 'Install the Windows SDK packaging tools.' }
    & $tool.FullName pack /o /d $publish /p "$out/IndicoInk-Native-$Architecture.msix"
    if ($LASTEXITCODE) { throw 'MSIX packaging failed.' }
} finally {
    $stage.Delete($true)
}
