param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture,
    [switch]$Msix
)
$ErrorActionPreference = 'Stop'

function Assert-PackageFile([string]$RelativePath) {
    $path = Join-Path $Directory $RelativePath
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing package file '$path'." }
}
function Assert-ManifestValue([string]$Name, [string]$Actual, [string]$Expected) {
    if ($Actual -cne $Expected) {
        throw "AppxManifest.xml $Name expected '$Expected', found '$Actual'."
    }
}

foreach ($file in 'IndicoInk.exe','IndicoInk.pri','Mcp/IndicoInk.Mcp.exe') {
    Assert-PackageFile $file
}
if (!$Msix) {
    foreach ($extra in 'Brand','AppxManifest.xml','resources.pri') {
        if (Test-Path -LiteralPath (Join-Path $Directory $extra)) {
            throw "Unexpected MSIX content '$extra' in portable directory '$Directory'. Publish into a clean directory."
        }
    }
    return
}

foreach ($file in 'resources.pri','AppxManifest.xml','Brand/PackageLogo.png','Brand/Tile.png','Brand/Icon.png') {
    Assert-PackageFile $file
}
[xml]$manifest = Get-Content -Raw -LiteralPath (Join-Path $Directory 'AppxManifest.xml')
$package = $manifest.Package
$app = $package.Applications.Application
$alias = $app.Extensions.Extension | Where-Object Category -CEQ 'windows.appExecutionAlias'
Assert-ManifestValue 'ProcessorArchitecture' $package.Identity.ProcessorArchitecture $Architecture
Assert-ManifestValue 'Application Executable' $app.Executable 'IndicoInk.exe'
Assert-ManifestValue 'appExecutionAlias Executable' $alias.Executable 'Mcp\IndicoInk.Mcp.exe'
Assert-ManifestValue 'ExecutionAlias Alias' $alias.AppExecutionAlias.ExecutionAlias.Alias 'IndicoInk.Mcp.exe'
Assert-ManifestValue 'Logo' $package.Properties.Logo 'Brand\PackageLogo.png'
Assert-ManifestValue 'Square150x150Logo' $app.VisualElements.Square150x150Logo 'Brand\Tile.png'
Assert-ManifestValue 'Square44x44Logo' $app.VisualElements.Square44x44Logo 'Brand\Icon.png'
