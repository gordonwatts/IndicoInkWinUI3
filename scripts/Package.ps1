param([string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
$out=if($OutputDirectory){[IO.Path]::GetFullPath($OutputDirectory)}else{Join-Path $repo 'artifacts'}
$publish=Join-Path $out 'IndicoInk-x64'
dotnet publish "$repo/src/IndicoInk" -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $publish
if($LASTEXITCODE){throw 'Publishing failed.'}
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
