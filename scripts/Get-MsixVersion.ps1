param([Parameter(Mandatory)][string]$Tag)

if ($Tag -cnotmatch '\A(?<base>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:b(?<beta>[1-9][0-9]*))?\z') {
    throw "Expected a release tag such as 1.0.0 or 1.0.0b1."
}
$base = $Matches.base
$beta = $Matches.beta
foreach ($part in $base.Split('.')) {
    [uint16]$component = 0
    if (![uint16]::TryParse($part, [ref]$component)) { throw 'Version components must be at most 65535.' }
}
# Windows orders all four components numerically. Reserve the last revision for the final release.
[uint16]$revision = 65535
if ($beta -and (![uint16]::TryParse($beta, [ref]$revision) -or $revision -eq 65535)) {
    throw 'Beta numbers must be between 1 and 65534.'
}
"$base.$revision"
