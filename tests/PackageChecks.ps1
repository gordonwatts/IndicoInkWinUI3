param([string]$Archives)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$validate = Join-Path $repo 'scripts/Assert-PackageLayout.ps1'

function Assert-Rejected([string]$Expected, [scriptblock]$Check) {
    try { & $Check }
    catch {
        if (!$_.Exception.Message.Contains($Expected)) { throw }
        return
    }
    throw "Expected layout validation to reject '$Expected'."
}

foreach ($arch in 'x64','arm64') {
    $root = [IO.Directory]::CreateTempSubdirectory('IndicoInk-layout-')
    try {
        $path = $root.FullName
        $common = 'IndicoInk.exe','IndicoInk.pri','Mcp/IndicoInk.Mcp.exe'
        $assets = 'resources.pri','Brand/Tile.png','Brand/PackageLogo.png','Brand/Icon.png'
        foreach ($file in $common) {
            $null = New-Item -Path (Join-Path $path $file) -ItemType File -Force
        }
        & $validate -Directory $path -Architecture $arch
        foreach ($file in $assets) {
            $null = New-Item -Path (Join-Path $path $file) -ItemType File -Force
        }
        [xml]$xml = Get-Content -Raw -LiteralPath "$repo/packaging/AppxManifest.xml"
        $xml.Package.Identity.ProcessorArchitecture = $arch
        $manifest = Join-Path $path 'AppxManifest.xml'
        $xml.Save($manifest)
        $check = { & $validate -Directory $path -Architecture $arch -Msix }
        & $check
        Assert-Rejected 'Brand' { & $validate -Directory $path -Architecture $arch }
        foreach ($file in $common + $assets + 'AppxManifest.xml') {
            $required = Join-Path $path $file
            [IO.File]::Move($required,"$required.absent")
            Assert-Rejected $required $check
            if ($file -in $common) {
                Assert-Rejected $required { & $validate -Directory $path -Architecture $arch }
            }
            [IO.File]::Move("$required.absent",$required)
        }
        $app = $xml.Package.Applications.Application
        $extension = $app.Extensions.Extension
        foreach ($case in @(
            @($xml.Package.Identity, 'ProcessorArchitecture', 'ProcessorArchitecture'),
            @($app, 'Executable', 'Application Executable'),
            @($extension, 'Executable', 'appExecutionAlias Executable'),
            @($extension.AppExecutionAlias.ExecutionAlias, 'Alias', 'ExecutionAlias Alias')
        )) {
            $node, $attribute, $label = $case
            $old = $node.GetAttribute($attribute)
            $node.SetAttribute($attribute, 'wrong')
            $xml.Save($manifest)
            Assert-Rejected $label $check
            $node.SetAttribute($attribute, $old)
        }
        Write-Output "PASS $arch required paths, portable exclusions, architecture, executables and alias."

        # Optional check of actual Package.ps1 and unsigned PackageRelease.ps1 outputs.
        if ($Archives) {
            foreach ($archive in "IndicoInk-Windows-$arch.zip","IndicoInk-Native-$arch.msix") {
                $target = Join-Path $path "$archive.unpacked"
                [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $Archives $archive), $target)
                & $validate -Directory $target -Architecture $arch -Msix:($archive.EndsWith('.msix'))
                Write-Output "PASS $archive contents."
            }
        }
    } finally {
        $root.Delete($true)
    }
}
