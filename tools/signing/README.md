# Code signing for the Prism AI suite

This folder holds the suite's **development** code-signing certificate: the public part and the script that makes it. Use it to sign NuGet packages and binaries locally and in CI, so that the signing steps are built and tested before a real certificate exists.

| | |
|---|---|
| Subject | `CN=Prism AI Code Signing (development), O=Prism AI` |
| Key | RSA 3072-bit, SHA-256, code-signing usage |
| Valid | 2026-12-23 to 2029-12-23 |
| SHA-256 fingerprint | `427A1A085AD358F98719F91BEDBAEAFDE49F719F23C58E3DF0C64389D07D6827` |
| Public certificate | [`prism-ai-code-signing.cer`](prism-ai-code-signing.cer), safe to commit |

The private key is **not** in the repository. The script exports it as a PFX with a random password to `~/.prism-ai/signing/` on the machine that ran it. Only the current user can read that folder. The repository's `.gitignore` refuses `*.pfx` and `*.p12` files.

## It is self-signed

Nothing trusts this certificate until someone trusts it explicitly:

- `dotnet nuget verify` reports `NU3018: ... not trusted by the trust provider`, although the signature and fingerprint are correct.
- **nuget.org refuses packages signed with it.** A public release needs a code-signing certificate from a certificate authority. The authority checks the organisation first, and current rules require the key to be held in hardware or a cloud key vault, such as Azure Trusted Signing or an HSM-backed certificate in a key vault. That certificate replaces this one; the signing steps stay the same.

To trust the development certificate on your own machine, import the `.cer` into **Trusted Root Certification Authorities**. Windows asks for confirmation; use a test machine where possible.

## Sign and verify a package

```powershell
$pfx = "$HOME/.prism-ai/signing/prism-ai-code-signing.pfx"
$pw  = Get-Content "$HOME/.prism-ai/signing/prism-ai-code-signing.password.txt" -Raw
dotnet nuget sign <package>.nupkg --certificate-path $pfx --certificate-password $pw `
    --timestamper http://timestamp.digicert.com
dotnet nuget verify <package>.nupkg --all `
    --certificate-fingerprint 427A1A085AD358F98719F91BEDBAEAFDE49F719F23C58E3DF0C64389D07D6827
```

A timestamp keeps the signature valid after the certificate expires. The timestamp server receives only a hash of the package.

## In CI

Store the PFX as a base64 repository secret, with its password as a second secret, for example `PRISM_SIGNING_PFX_BASE64` and `PRISM_SIGNING_PFX_PASSWORD`. The release job then decodes the PFX to a temporary file, signs, and deletes the file. Never print either value in a log.

## Make a new one

```powershell
./tools/signing/New-PrismCodeSigningCertificate.ps1          # refuses if a valid one is already in the store
./tools/signing/New-PrismCodeSigningCertificate.ps1 -Force   # make another
```

The script puts the certificate in `Cert:\CurrentUser\My` and the PFX and password in `~/.prism-ai/signing/`. It also rewrites `prism-ai-code-signing.cer` here. After a new one, update the fingerprint above and in anything that pins it.
