param([Parameter(Mandatory)][string]$Repository)
$ErrorActionPreference = 'Stop'
$public = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path (Split-Path $PSScriptRoot) 'packaging/IndicoInk.cer'))
$signer = Get-Item "Cert:\CurrentUser\My\$($public.Thumbprint)"
if (!$signer.HasPrivateKey) { throw 'Run this from the Windows account that holds the release-signing key.' }
$password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$bytes = $signer.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $password)
@{ pfx = [Convert]::ToBase64String($bytes); password = $password } | ConvertTo-Json -Compress |
    gh secret set WINDOWS_SIGNING_CREDENTIAL --repo $Repository --env windows-release
if ($LASTEXITCODE) { throw 'Could not configure the release environment secret.' }
