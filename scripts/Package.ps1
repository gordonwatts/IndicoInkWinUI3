param(
    [string]$OutputDirectory,
    [ValidateSet('x64', 'arm64')][string]$Architecture = 'x64'
)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
$out=if($OutputDirectory){[IO.Path]::GetFullPath($OutputDirectory)}else{Join-Path $repo 'artifacts'}
$publish=Join-Path $out "IndicoInk-$Architecture"
dotnet publish "$repo/src/IndicoInk" -c Release -r "win-$Architecture" --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $publish
if($LASTEXITCODE){throw 'Publishing failed.'}
$mcp=Join-Path $publish 'Mcp'
dotnet publish "$repo/src/IndicoInk.Mcp" -c Release -r "win-$Architecture" --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $mcp
if($LASTEXITCODE){throw 'MCP server publishing failed.'}
& "$PSScriptRoot/Assert-PackageLayout.ps1" -Directory $publish -Architecture $Architecture
$zip=Join-Path $out "IndicoInk-Windows-$Architecture.zip"
$temporaryZip="$zip.$([guid]::NewGuid()).tmp"
try {
    [IO.Compression.ZipFile]::CreateFromDirectory($publish,$temporaryZip)
    [IO.File]::Move($temporaryZip,$zip,$true)
} finally {
    [IO.File]::Delete($temporaryZip)
}
Write-Output "Portable application: $publish/IndicoInk.exe"
Write-Output "Portable ZIP: $zip"
