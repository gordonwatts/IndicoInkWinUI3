$ErrorActionPreference = 'Stop'
if ($env:GITHUB_EVENT_NAME -ne 'release' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Run release signing on the disposable GitHub-hosted Windows release runner.'
}
if (!$env:SIGNING_CREDENTIAL) { throw 'Configure WINDOWS_SIGNING_CREDENTIAL in the windows-release environment.' }
$repo = Split-Path $PSScriptRoot
$publicFile = Join-Path $repo 'packaging/IndicoInk.cer'
$public = [Security.Cryptography.X509Certificates.X509Certificate2]::new($publicFile)
$package = Join-Path $repo 'artifacts/IndicoInk-Native-x64.msix'
$kits = Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' 'KitsRoot10'
$tool = Get-ChildItem "$kits/bin/*/x64/signtool.exe" | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$tool) { throw 'Install the Windows SDK signing tools.' }
$credential = $env:SIGNING_CREDENTIAL | ConvertFrom-Json
$env:SIGNING_CREDENTIAL = $null
$pfx = Join-Path $env:RUNNER_TEMP ("release-" + [guid]::NewGuid() + ".pfx")
try {
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($credential.pfx))
    $password = ConvertTo-SecureString $credential.password -AsPlainText -Force
    $signer = Import-PfxCertificate -FilePath $pfx -Password $password -CertStoreLocation Cert:\CurrentUser\My
    if ($signer.Thumbprint -ne $public.Thumbprint -or !$signer.HasPrivateKey) { throw 'Signing key does not match the public certificate.' }
    & $tool.FullName sign /s My /sha1 $public.Thumbprint /fd SHA256 /tr https://timestamp.digicert.com /td SHA256 $package
    if ($LASTEXITCODE) { throw 'Signing or timestamping failed.' }
    # Only the disposable verifier needs a trust anchor for this self-signed leaf.
    Import-Certificate -FilePath $publicFile -CertStoreLocation Cert:\CurrentUser\Root | Out-Null
    & $tool.FullName verify /pa /all /tw $package
    if ($LASTEXITCODE) { throw 'Signature or timestamp verification failed.' }
} finally {
    [IO.File]::Delete($pfx)
}
