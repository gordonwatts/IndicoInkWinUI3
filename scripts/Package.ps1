$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
$out=Join-Path $repo 'artifacts'
$publish=Join-Path $out 'IndicoInk-x64'
dotnet publish "$repo/src/IndicoInk" -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $publish
if($LASTEXITCODE){throw 'Publishing failed.'}
$brand=New-Item -ItemType Directory -Force "$publish/Brand"
Add-Type -AssemblyName System.Drawing
$ico=[Drawing.Icon]::new("$repo/src/IndicoInk/Assets/indicoink.ico",256,256)
$bitmap=$ico.ToBitmap()
try {
    foreach($entry in @{Store=50;Tile=150;Icon=44}.GetEnumerator()){
        $resized=[Drawing.Bitmap]::new($bitmap,$entry.Value,$entry.Value)
        try {$resized.Save((Join-Path $brand.FullName ($entry.Key+'.png')),[Drawing.Imaging.ImageFormat]::Png)}
        finally {$resized.Dispose()}
    }
} finally {$bitmap.Dispose();$ico.Dispose()}
Copy-Item "$repo/packaging/AppxManifest.xml" "$publish/AppxManifest.xml" -Force
$kits=Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' 'KitsRoot10'
$tool=Get-ChildItem "$kits/bin/*/x64/makeappx.exe" | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if(!$tool){throw 'Install the Windows SDK packaging tools.'}
& $tool.FullName pack /o /d $publish /p "$out/IndicoInk-Native-x64.msix" | Select-Object -Last 4
if($LASTEXITCODE){throw 'MSIX packaging failed.'}
$zip=Join-Path $out 'IndicoInk-Windows-x64.zip'
$temporaryZip="$zip.$([guid]::NewGuid()).tmp"
try {
    [IO.Compression.ZipFile]::CreateFromDirectory($publish,$temporaryZip)
    [IO.File]::Move($temporaryZip,$zip,$true)
} finally {
    [IO.File]::Delete($temporaryZip)
}
Write-Output "Portable application: $publish/IndicoInk.exe"
Write-Output "Portable ZIP: $zip"
Write-Output "Unsigned Windows 11 development package: $out/IndicoInk-Native-x64.msix"
