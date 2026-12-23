<#
.SYNOPSIS
    Creates the self-signed code-signing certificate of the Prism AI suite, for development and CI signing.

.DESCRIPTION
    Creates an RSA 3072-bit, SHA-256 code-signing certificate in the current user's certificate store, then:
      - exports the private key as a PFX, with a random password, to a folder outside the repository
        (default: ~/.prism-ai/signing), readable by the current user only;
      - writes the public certificate (.cer, no private key) next to this script, so that it can be committed
        and used to verify signatures;
      - prints the SHA-256 fingerprint, which `dotnet nuget verify --certificate-fingerprint` and trust lists need.

    A self-signed certificate is trusted by nothing until someone trusts it explicitly. nuget.org does not accept
    packages signed with it; a public release needs a certificate from a certificate authority (see README.md).

.PARAMETER Subject
    The certificate's subject.

.PARAMETER Years
    How long the certificate is valid.

.PARAMETER OutDirectory
    Where the PFX and its password file go. Must be outside the repository.

.PARAMETER Force
    Create a new certificate even when one with the same subject is already in the store.

.EXAMPLE
    ./tools/signing/New-PrismCodeSigningCertificate.ps1
#>
[CmdletBinding()]
param(
    [string] $Subject = 'CN=Prism AI Code Signing (development), O=Prism AI',
    [ValidateRange(1, 5)] [int] $Years = 3,
    [string] $OutDirectory = (Join-Path $HOME '.prism-ai/signing'),
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -and $PSVersionTable.PSEdition -eq 'Core') { throw 'This script uses the Windows certificate store (New-SelfSignedCertificate). Run it on Windows.' }

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$outFull = [IO.Path]::GetFullPath($OutDirectory)
if ($outFull.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase)) { throw "OutDirectory must be outside the repository ($repoRoot): the PFX holds the private key." }

$existing = @(Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Subject -and $_.NotAfter -gt (Get-Date) })
if ($existing.Count -gt 0 -and -not $Force) {
    throw "A valid certificate with subject '$Subject' is already in Cert:\CurrentUser\My (thumbprint $($existing[0].Thumbprint)). Use -Force to create another."
}

$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
    -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -KeyUsage DigitalSignature -NotAfter (Get-Date).AddYears($Years) -CertStoreLocation Cert:\CurrentUser\My

# The private key: a PFX with a random password, outside the repository, readable by the current user only.
New-Item -ItemType Directory -Force $outFull | Out-Null
$pfxPath = Join-Path $outFull 'prism-ai-code-signing.pfx'
$passwordPath = Join-Path $outFull 'prism-ai-code-signing.password.txt'
$bytes = [byte[]]::new(32); [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$plain = [Convert]::ToBase64String($bytes)
$password = ConvertTo-SecureString $plain -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $password | Out-Null
Set-Content -Path $passwordPath -Value $plain -NoNewline
foreach ($path in $outFull, $pfxPath, $passwordPath) {
    icacls $path /inheritance:r /grant:r "$($env:USERNAME):(F)" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed on $path" }
}

# The public certificate, safe to commit.
$cerPath = Join-Path $PSScriptRoot 'prism-ai-code-signing.cer'
Export-Certificate -Cert $cert -FilePath $cerPath -Type CERT | Out-Null

$sha256 = [Security.Cryptography.SHA256]::HashData($cert.RawData)
$fingerprint = [Convert]::ToHexString($sha256)

[pscustomobject]@{
    Subject            = $cert.Subject
    Thumbprint         = $cert.Thumbprint
    Sha256Fingerprint  = $fingerprint
    NotBefore          = $cert.NotBefore.ToString('yyyy-MM-dd')
    NotAfter           = $cert.NotAfter.ToString('yyyy-MM-dd')
    Store              = "Cert:\CurrentUser\My\$($cert.Thumbprint)"
    Pfx                = $pfxPath
    PasswordFile       = $passwordPath
    PublicCertificate  = $cerPath
} | Format-List
