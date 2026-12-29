#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Makes the secrets of a Compose deployment of Prism AI Studio (T12.4; deploy/README.md), and each profile's .env from its .env.example.

.DESCRIPTION
    ./deploy/secrets.ps1                  writes deploy/secrets/ once: a file that exists is kept, so that running it again changes nothing
    ./deploy/secrets.ps1 -Path <folder>   writes them elsewhere; with -SecretsOnly, no profile's .env (the deployment tests)

    owner_password        the database's owner, which the migrator connects as; it owns every schema
    app_password          the hosts' login prism_app: data rights only, row-level security forced (L11, section 6)
    management_password   Prism-Agents' management login prism_mgmt: reads across tenants for its retention pass and a workspace's deletion
    pgpass                the three logins in PostgreSQL's password-file form, which the connection strings name (Passfile=/run/secrets/pgpass)
    key_ring_key          32 random bytes in base64 that encrypt the host's Data Protection key ring in the database: back it up apart from the
                          database, and give every instance the same one; without it the secrets the ring wraps cannot be read again
    rag_key_encryption_key  the same for Prism-RAG's key rings, where the deployment runs Prism-RAG beside Studio (minimal/compose.context.yaml)
#>
[CmdletBinding()]
param([string] $Path = (Join-Path $PSScriptRoot 'secrets'), [switch] $SecretsOnly)
$ErrorActionPreference = 'Stop'

function New-Secret([int] $Bytes) { [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes($Bytes)) }
function New-Password { (New-Secret 24).Replace('+', 'A').Replace('/', 'B').Replace('=', '') }

New-Item -ItemType Directory -Force $Path | Out-Null
$made = @()
foreach ($name in 'owner_password', 'app_password', 'management_password') {
    $file = Join-Path $Path $name
    if (-not (Test-Path $file)) { [System.IO.File]::WriteAllText($file, (New-Password)); $made += $name }
}

foreach ($name in 'key_ring_key', 'rag_key_encryption_key') {
    $file = Join-Path $Path $name
    if (-not (Test-Path $file)) { [System.IO.File]::WriteAllText($file, (New-Secret 32)); $made += $name }
}

# The password file of the three logins, rewritten from the passwords each time so that it never disagrees with them.
$read = { param($n) (Get-Content -Raw (Join-Path $Path $n)).Trim() }
$pgpass = @(
    "*:*:*:prism_owner:$(& $read 'owner_password')",
    "*:*:*:prism_app:$(& $read 'app_password')",
    "*:*:*:prism_mgmt:$(& $read 'management_password')"
) -join "`n"
[System.IO.File]::WriteAllText((Join-Path $Path 'pgpass'), $pgpass + "`n")

# The containers run as an unprivileged user, which must read the mounted files; on Linux they are made readable, the folder itself is the boundary.
if (-not $IsWindows) {
    chmod 700 $Path
    Get-ChildItem $Path -File | ForEach-Object { chmod 644 $_.FullName }
}

# Each profile's settings, from its example, where none exists yet.
foreach ($example in ($SecretsOnly ? @() : @(Get-ChildItem $PSScriptRoot -Recurse -Filter .env.example -File))) {
    $settings = Join-Path $example.DirectoryName '.env'
    if (-not (Test-Path $settings)) { Copy-Item $example.FullName $settings; $made += [System.IO.Path]::GetRelativePath($PSScriptRoot, $settings) }
}

Write-Host ($made.Count -eq 0 ? "Nothing to make: $Path holds every secret." : "Made: $($made -join ', ') (in $Path and the profiles).")
