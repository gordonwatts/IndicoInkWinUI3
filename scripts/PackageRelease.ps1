$ErrorActionPreference = 'Stop'
if ($env:GITHUB_EVENT_NAME -ne 'release') { throw 'MSIX packaging requires a published GitHub release.' }
$releaseEvent = Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json
if ($releaseEvent.action -ne 'published') { throw 'Expected a published release.' }
$tag = $releaseEvent.release.tag_name
if ($tag -notmatch '^v?(\d+\.\d+\.\d+(?:\.\d+)?)$') { throw "Expected a numeric version tag such as v1.2.3 or v1.2.3.4." }
$version = [version]$Matches[1]
$parts = @($version.Major, $version.Minor, $version.Build, [Math]::Max(0, $version.Revision))
if (($parts -join '.') -eq '0.0.0.0' -or ($parts | Where-Object { $_ -gt 65535 })) { throw 'Version components must fit in 16 bits and the version must be positive.' }

$repo = Split-Path $PSScriptRoot
$out = Join-Path $repo 'artifacts'
$publish = Join-Path $out 'IndicoInk-x64'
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
$manifest.Package.Identity.Version = $parts -join '.'
$manifest.Save("$publish/AppxManifest.xml")
$kits = Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' 'KitsRoot10'
$tool = Get-ChildItem "$kits/bin/*/x64/makeappx.exe" | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$tool) { throw 'Install the Windows SDK packaging tools.' }
& $tool.FullName pack /o /d $publish /p "$out/IndicoInk-Native-x64.msix"
if ($LASTEXITCODE) { throw 'MSIX packaging failed.' }
