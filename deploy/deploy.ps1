#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deploys and operates the whole Prism AI suite on one machine with Docker Compose: Prism AI Studio, Prism-RAG, Prism Gateway, Prism-Agents
    and Prism AI Workflow.

.DESCRIPTION
    One entry point over each product's own deployment, which it runs as the product documents it, never a copy of it:

      Product            Deployed with                                                     Default address
      Prism AI Studio    products/Prism-Studio/deploy (minimal or standard profile)        http://localhost:8080
      Prism-RAG          beside Studio through Studio's context overlay (minimal), or       inside Studio (minimal), or
                         products/Prism-RAG/Prism-RAG/deploy/compose/minimal on its own     http://localhost:8081
      Prism Gateway      products/Prism-Gateway/deploy/deploy.ps1                           http://127.0.0.1:8082
      Prism-Agents       products/Prism-Agents/deploy/deploy.ps1                            http://127.0.0.1:8083
      Prism AI Workflow  deploy/workflow/compose.yaml (the service host and PostgreSQL)     http://localhost:8084

    Studio carries Prism Gateway, Prism AI Workflow and Prism-Agents inside its own image as libraries; the standalone Gateway, Agents and Workflow
    stacks are the products' own hosts, for use apart from Studio. Every product keeps its data on the suite's one PostgreSQL server (deploy/database,
    with pgvector), each in a database of its own: Studio and Prism-RAG beside it in `prism`. The ports are in deploy/suite.env.

    Verbs:
      init      Writes deploy/suite.env, the database's password and certificates, and each product's secrets and settings, each only if absent.
      images    Builds the products' images from the source at this commit, tagged with the suite's version (local images).
      up        Starts the database, makes each product's logins and database on it, then starts the products and waits until each is ready:
                Prism-Agents, Gateway and Workflow first, then Prism-RAG, then Studio.
      down      Stops them, Studio first, and the database with the whole suite. With -Volumes -Force it also deletes their data.
      status    Shows each product's containers and whether it answers ready.
      logs      Shows one product's logs (-Products names one), or one service's (-Service); -Follow keeps them coming.
      urls      Prints where each product answers.

.EXAMPLE
    ./deploy/deploy.ps1 init
    ./deploy/deploy.ps1 images
    ./deploy/deploy.ps1 up

.EXAMPLE
    ./deploy/deploy.ps1 up -Products studio,rag -StudioProfile standard
    ./deploy/deploy.ps1 logs -Products studio -Service studio -Follow
    ./deploy/deploy.ps1 down -Volumes -Force
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Position = 0, Mandatory)]
    [ValidateSet('init', 'images', 'up', 'down', 'status', 'logs', 'urls')]
    [string] $Verb,

    # The products to act on; all by default.
    [ValidateSet('all', 'studio', 'rag', 'gateway', 'agents', 'workflow')]
    [string[]] $Products = @('all'),

    # Studio's profile: minimal (one container; Prism-RAG beside it through the context overlay) or standard (two studio and two runtime instances
    # behind a balancer; Prism-RAG as its own deployment, which Studio reaches over HTTP).
    [ValidateSet('minimal', 'standard')]
    [string] $StudioProfile = 'minimal',

    # local: the images built on this machine (./deploy/deploy.ps1 images). published: the products' images from the registry (PRISM_REGISTRY).
    [ValidateSet('local', 'published')]
    [string] $Images = 'local',

    # The suite's version: the images' tag. PRISM_SUITE_VERSION in deploy/suite.env when not given.
    [string] $Version,

    # logs: one service of the product, and whether to keep following.
    [string] $Service,
    [switch] $Follow,

    # down: also delete the volumes (the databases, files and models). Needs -Force.
    [switch] $Volumes,
    [switch] $Force,

    # up: seconds to wait for each product to be ready.
    [int] $Timeout = 300
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$SuiteRoot = Split-Path -Parent $PSScriptRoot
$Roots = @{
    studio   = Join-Path $SuiteRoot 'products/Prism-Studio'
    rag      = Join-Path $SuiteRoot 'products/Prism-RAG/Prism-RAG'
    gateway  = Join-Path $SuiteRoot 'products/Prism-Gateway'
    agents   = Join-Path $SuiteRoot 'products/Prism-Agents'
    workflow = Join-Path $SuiteRoot 'products/Prism-Workflow'
}
$SuiteEnvFile = Join-Path $PSScriptRoot 'suite.env'
$WorkflowCompose = Join-Path $PSScriptRoot 'workflow/compose.yaml'
$WorkflowSecrets = Join-Path $PSScriptRoot 'workflow/secrets'
$StudioRagOverlay = Join-Path $PSScriptRoot 'overlays/studio-reaches-rag.yaml'
$RagStudioOverlay = Join-Path $PSScriptRoot 'overlays/rag-trusts-studio.yaml'
# The suite's one PostgreSQL server (deploy/database), and the overlays that point each product at it instead of a server of its own.
$DatabaseRoot = Join-Path $PSScriptRoot 'database'
$DatabaseCompose = Join-Path $DatabaseRoot 'compose.yaml'
$DatabaseCa = Join-Path $DatabaseRoot 'certs/ca.crt'
$SharedDatabase = @{
    studio        = Join-Path $PSScriptRoot 'overlays/shared-database-studio.yaml'
    studioRuntime = Join-Path $PSScriptRoot 'overlays/shared-database-studio-runtime.yaml'
    studioContext = Join-Path $PSScriptRoot 'overlays/shared-database-studio-context.yaml'
    rag           = Join-Path $PSScriptRoot 'overlays/shared-database-rag.yaml'
    gateway       = Join-Path $PSScriptRoot 'overlays/shared-database-gateway.yaml'
    agents        = Join-Path $PSScriptRoot 'overlays/shared-database-agents.yaml'
}
# Each product's database on the suite's server. Prism-RAG beside a minimal Studio shares Studio's.
$DatabaseName = @{ studio = 'prism'; rag = 'prismrag'; gateway = 'prism_gateway'; agents = 'prism_agents'; workflow = 'prism_workflow' }
$Order = @('studio', 'rag', 'gateway', 'agents', 'workflow')
# Prism-RAG's own deployment runs as a project of the suite's, apart from the prismrag project a developer of Prism-RAG uses on this machine.
$RagProject = 'prism-suite-rag'

# ------------------------------------------------------------------------------------------------------------------------------ helpers

function Read-EnvFile([string] $Path) {
    $values = [ordered]@{}
    if (Test-Path $Path) {
        foreach ($line in Get-Content $Path) {
            if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$') { $values[$Matches[1]] = $Matches[2].Trim() }
        }
    }
    return $values
}

# Sets one key of a product's generated, git-ignored .env, keeping every other line as it is.
function Set-EnvFileValue([string] $Path, [string] $Name, [string] $Value) {
    $lines = @(Get-Content $Path)
    $pattern = "^\s*$([regex]::Escape($Name))\s*="
    if ($lines | Where-Object { $_ -match $pattern }) {
        $lines = $lines | ForEach-Object { if ($_ -match $pattern) { "$Name=$Value" } else { $_ } }
    } else {
        $lines += "$Name=$Value"
    }
    Set-Content -Path $Path -Value $lines
}

function Invoke-Native([string] $What, [scriptblock] $Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE." }
}

# Runs a block with environment variables set for it alone (Compose reads them before a project's .env).
function Use-Environment([System.Collections.IDictionary] $Variables, [scriptblock] $Block) {
    $saved = @{}
    foreach ($name in $Variables.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, [string] $Variables[$name])
    }
    try { & $Block }
    finally { foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) } }
}

function Invoke-Compose([string[]] $Files, [string[]] $Arguments, [string] $Project) {
    $fileArguments = @($Files | ForEach-Object { '-f', $_ }) + $(if ($Project) { @('--project-name', $Project) } else { @() })
    Invoke-Native "docker compose $($Arguments -join ' ')" { docker compose @fileArguments @Arguments }
}

function New-RandomBase64([int] $Bytes) { [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes($Bytes)) }

function Test-Ready([string] $Url) {
    try { return (Invoke-WebRequest -Uri $Url -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 200 } catch { return $false }
}

function Wait-Ready([string] $Name, [string] $Url) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Timeout)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-Ready $Url) { Write-Host "$Name is ready: $Url" -ForegroundColor Green; return }
        Start-Sleep -Seconds 3
    }
    throw "$Name was not ready at $Url within $Timeout s. ./deploy/deploy.ps1 logs -Products <product> shows why."
}

# --------------------------------------------------------------------------------------------------------------------------- settings

$Settings = Read-EnvFile (Join-Path $PSScriptRoot 'suite.env.example')
foreach ($entry in (Read-EnvFile $SuiteEnvFile).GetEnumerator()) { $Settings[$entry.Key] = $entry.Value }
if (-not $Version) { $Version = $Settings['PRISM_SUITE_VERSION'] }
$Registry = $Settings['PRISM_REGISTRY']
$Port = @{
    studio   = $Settings['PRISM_STUDIO_PORT']
    rag      = $Settings['PRISM_RAG_PORT']
    gateway  = $Settings['PRISM_GATEWAY_PORT']
    agents   = $Settings['PRISM_AGENTS_PORT']
    workflow = $Settings['PRISM_WORKFLOW_PORT']
}

$Selected = @(if ($Products -contains 'all') { $Order } else { $Order | Where-Object { $_ -in $Products } })

# Prism-RAG beside a minimal Studio runs inside Studio's own project (its context overlay, on Studio's database). Otherwise it is its own
# deployment, and a standard Studio deployed with it reaches it over HTTP and is the issuer of the tokens it accepts.
$RagMode = if ('rag' -notin $Selected) { 'none' } elseif ('studio' -in $Selected -and $StudioProfile -eq 'minimal') { 'overlay' } else { 'standalone' }
# A minimal Studio that was started with Prism-RAG inside its project keeps it when Studio is named without it: otherwise bringing Studio up
# again by itself would recreate it with the context layer switched off, while Prism-RAG keeps running beside it unused.
if ($RagMode -eq 'none' -and 'studio' -in $Selected -and $StudioProfile -eq 'minimal' -and $Verb -in 'up', 'status') {
    $ragInStudio = @(docker ps --all --quiet --filter 'label=com.docker.compose.service=prism-rag' --filter 'label=com.docker.compose.project=prism-studio' 2>$null).Count -gt 0
    if ($ragInStudio) {
        Write-Host "Prism-RAG runs inside Studio's project: keeping it (name -Products studio,rag to say so; down -Products studio,rag removes it)." -ForegroundColor DarkGray
        $RagMode = 'overlay'
        $Selected = @($Order | Where-Object { $_ -in $Selected -or $_ -eq 'rag' })
    }
}
$StudioWithRag = 'studio' -in $Selected -and $RagMode -ne 'none'

# The images, by product: the names the products' own builds tag on this machine, or the names they publish under.
$Image = if ($Images -eq 'local') {
    @{
        StudioPrefix = 'prism-studio'
        RagPrefix    = 'ghcr.io/oss-brewers'   # Prism-RAG's ./build.ps1 images tags its images with the registry's name on this machine
        Gateway      = "prism-gateway:$Version"
        AgentsHost   = "prism-agents/host:$Version"
        Executor     = "prism-agents/executor:$Version"
        Workflow     = "prism-workflow:$Version"
        Migrator     = "prism-workflow-migrator:$Version"
    }
} else {
    @{
        StudioPrefix = $Registry
        RagPrefix    = $Registry
        Gateway      = "$Registry/prism-modelgateway:$Version"
        AgentsHost   = "$Registry/prism-agents-host:$Version"
        Executor     = "$Registry/prism-agents-executor:$Version"
        Workflow     = "$Registry/prism-workflow:$Version"
        # Prism AI Workflow publishes no migrator: the suite builds its own on this machine either way (images).
        Migrator     = "prism-workflow-migrator:$Version"
    }
}

function Get-StudioFiles {
    $folder = Join-Path $Roots.studio "deploy/$StudioProfile"
    $files = @((Join-Path $folder 'compose.yaml'), $SharedDatabase.studio)
    if ($StudioProfile -eq 'standard') { $files += $SharedDatabase.studioRuntime }
    if ($RagMode -eq 'overlay') { $files += (Join-Path $folder 'compose.context.yaml'), $SharedDatabase.studioContext }
    if ($RagMode -eq 'standalone' -and $StudioProfile -eq 'standard' -and 'studio' -in $Selected) { $files += $StudioRagOverlay }
    return $files
}

function Get-StudioEnvironment {
    $variables = [ordered]@{
        PRISM_STUDIO_IMAGE_PREFIX = $Image.StudioPrefix
        PRISM_STUDIO_VERSION      = $Version
        PRISM_STUDIO_HTTP_PORT    = $Port.studio
        PRISM_STUDIO_PUBLIC_URL   = "http://localhost:$($Port.studio)"
        # Studio is reached at http://localhost here: without this it refuses sign-in outside development (studio.auth.https_required).
        PRISM_STUDIO_ALLOW_PLAIN_HTTP = 'true'
        # The suite's PostgreSQL (shared-database-studio.yaml), reached inside the Docker network without TLS as Studio's own server was.
        PRISM_STUDIO_DB_HOST      = 'prism-postgres'
        PRISM_RAG_IMAGE_PREFIX    = $Image.RagPrefix
        PRISM_RAG_VERSION         = $Version
    }
    if ($RagMode -eq 'standalone' -and $StudioProfile -eq 'standard') {
        $variables['PRISM_STUDIO_CONTEXT_ENABLED'] = 'true'
        $variables['PRISM_RAG_URL'] = "http://host.docker.internal:$($Port.rag)"
    }
    return $variables
}

function Get-RagFiles {
    $files = @((Join-Path $Roots.rag 'deploy/compose/minimal/compose.yaml'), $SharedDatabase.rag)
    if ($StudioWithRag) { $files += $RagStudioOverlay }
    return $files
}

function Get-RagEnvironment {
    $variables = [ordered]@{
        PRISM_RAG_IMAGE_PREFIX = $Image.RagPrefix
        PRISM_RAG_VERSION      = $Version
        PRISM_RAG_HTTP_PORT    = $Port.rag
        PRISM_RAG_PUBLIC_URL   = "http://localhost:$($Port.rag)"
    }
    if ($StudioWithRag) {
        $variables['PRISM_RAG_ISSUER_AUTHORITY'] = "http://host.docker.internal:$($Port.studio)"
        $variables['PRISM_RAG_ISSUER'] = "http://localhost:$($Port.studio)"
        $variables['PRISM_RAG_ISSUER_AUDIENCE'] = 'prism-rag'
    }
    return $variables
}

function Get-WorkflowEnvironment {
    [ordered]@{ PRISM_WORKFLOW_IMAGE = $Image.Workflow; PRISM_WORKFLOW_MIGRATOR_IMAGE = $Image.Migrator; PRISM_WORKFLOW_PORT = $Port.workflow }
}

function Get-ProductScript([string] $Product) { Join-Path $Roots[$Product] 'deploy/deploy.ps1' }

# Runs Gateway's or Prism-Agents' own script with the suite's overlay (PRISM_COMPOSE_OVERRIDES), which points it at the suite's PostgreSQL.
function Invoke-ProductScript([string] $Product, [string] $ProductVerb, [hashtable] $Parameters = @{}) {
    $variables = [ordered]@{ PRISM_COMPOSE_OVERRIDES = $SharedDatabase[$Product]; PRISM_SUITE_DATABASE_CA = $DatabaseCa.Replace('\', '/') }
    Use-Environment $variables { & (Get-ProductScript $Product) $ProductVerb @Parameters }
}

# ------------------------------------------------------------------------------------------------------------ the suite's PostgreSQL

function Read-Secret([string] $Path) {
    if (-not (Test-Path $Path)) { throw "$Path is missing. Run ./deploy/deploy.ps1 init first." }
    return (Get-Content -Raw $Path).Trim()
}

# A CA of the suite's own and a certificate for the server's name on the network, prism-postgres, signed by it. Prism Gateway and Prism-Agents
# trust that CA alone (Root Certificate=...) and check the name (SSL Mode=VerifyFull), as with their own servers.
function New-DatabaseCertificates([string] $Folder) {
    New-Item -ItemType Directory -Force $Folder | Out-Null
    $now = [DateTimeOffset]::UtcNow
    $caKey = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    $caRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Prism AI suite database CA', $caKey, [Security.Cryptography.HashAlgorithmName]::SHA256)
    $caRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $true, 0, $true))
    $caRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
        [Security.Cryptography.X509Certificates.X509KeyUsageFlags]'KeyCertSign, CrlSign', $true))
    $caRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($caRequest.PublicKey, $false))
    $ca = $caRequest.CreateSelfSigned($now.AddDays(-1), $now.AddYears(10))

    $serverKey = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=prism-postgres', $serverKey, [Security.Cryptography.HashAlgorithmName]::SHA256)
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
        [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
    $usages = [Security.Cryptography.OidCollection]::new(); [void] $usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $false))
    $names = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('prism-postgres'); $names.AddDnsName('localhost')
    $request.CertificateExtensions.Add($names.Build($false))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509AuthorityKeyIdentifierExtension]::CreateFromCertificate($ca, $true, $false))
    $serial = [byte[]]::new(16); [Security.Cryptography.RandomNumberGenerator]::Fill($serial); $serial[0] = $serial[0] -band 0x7F
    $server = $request.Create($ca, $now.AddDays(-1), $now.AddYears(5), $serial)

    # The CA's key is not kept: a new certificate comes from a new CA (delete certs/ and run init again).
    Set-Content -Path (Join-Path $Folder 'ca.crt') -Value $ca.ExportCertificatePem() -NoNewline
    Set-Content -Path (Join-Path $Folder 'server.crt') -Value $server.ExportCertificatePem() -NoNewline
    Set-Content -Path (Join-Path $Folder 'server.key') -Value $serverKey.ExportPkcs8PrivateKeyPem() -NoNewline
    Write-Host "Wrote the database's CA and server certificate to $Folder (valid until $($server.NotAfter.ToString('yyyy-MM-dd')))."
}

function Initialize-Database {
    $secrets = New-Item -ItemType Directory -Force (Join-Path $DatabaseRoot 'secrets')
    $password = Join-Path $secrets 'postgres_password'
    if (Test-Path $password) { Write-Host "Kept $password" } else { [IO.File]::WriteAllText($password, (New-RandomBase64 24)); Write-Host "Wrote $password" }
    $certs = Join-Path $DatabaseRoot 'certs'
    if (Test-Path (Join-Path $certs 'server.crt')) { Write-Host "Kept $certs" } else { New-DatabaseCertificates $certs }
}

function Start-Database {
    foreach ($path in (Join-Path $DatabaseRoot 'secrets/postgres_password'), $DatabaseCa, (Join-Path $DatabaseRoot 'certs/server.crt'), (Join-Path $DatabaseRoot 'certs/server.key')) {
        if (-not (Test-Path $path)) { throw "$path is missing. Run ./deploy/deploy.ps1 init first." }
    }
    Write-Host '--- database' -ForegroundColor Cyan
    Invoke-Compose @($DatabaseCompose) @('up', '-d', '--wait', '--wait-timeout', "$Timeout")
}

function Test-DatabaseRunning {
    @(docker ps --quiet --filter 'label=com.docker.compose.project=prism-suite-database' --filter 'label=com.docker.compose.service=postgres').Count -gt 0
}

# psql inside the server's container, as its superuser over the socket; the statements (with the passwords) on standard input, never the command line.
function Invoke-DatabaseSql([string] $What, [string[]] $Statements) {
    $sql = (@('SET client_min_messages = warning;') + $Statements) -join "`n"
    Invoke-Native $What { $sql | docker compose -f $DatabaseCompose exec -T postgres psql -X -q -v ON_ERROR_STOP=1 -U postgres -d postgres }
}

# The database passwords of Gateway's or Prism-Agents' own .env.
function Read-ProductSecrets([string] $Product, [string[]] $Names) {
    $path = Join-Path $Roots[$Product] 'deploy/.env'
    $settings = Read-EnvFile $path
    foreach ($name in $Names) { if (-not $settings[$name]) { throw "$name is missing from $path. Run ./deploy/deploy.ps1 init first." } }
    return $settings
}

function ConvertTo-SqlLiteral([string] $Value) { "'" + $Value.Replace("'", "''") + "'" }

# A role, made when it is missing and then given its attributes, its password and its groups: on every up, so that a changed password follows.
function Get-RoleSql([string] $Name, [string] $Attributes, [string] $Password, [string[]] $InRoles = @()) {
    $alter = "ALTER ROLE $Name $Attributes" + $(if ($Password) { " PASSWORD $(ConvertTo-SqlLiteral $Password)" } else { '' }) + ';'
    @("DO `$`$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$Name') THEN CREATE ROLE $Name; END IF; END `$`$;", $alter) +
        @($InRoles | ForEach-Object { "GRANT $_ TO $Name;" })
}

# A product's database, made when it is missing. Roles are the server's, not a database's: no login may open it but the product's own.
function Get-DatabaseSql([string] $Name, [string] $Owner, [string[]] $Connect = @(), [switch] $Vector) {
    $lines = @(
        "SELECT 'CREATE DATABASE $Name OWNER $Owner' WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '$Name')\gexec",
        "REVOKE ALL ON DATABASE $Name FROM PUBLIC;"
    )
    if ($Connect.Count -gt 0) { $lines += "GRANT CONNECT, TEMPORARY ON DATABASE $Name TO $($Connect -join ', ');" }
    if ($Vector) { $lines += "\connect $Name", 'SET client_min_messages = warning;', 'CREATE EXTENSION IF NOT EXISTS vector;', '\connect postgres' }
    return $lines
}

# The logins and database of a product, from the product's own secrets: what its bundled server's image or init script made before.
function Get-ProvisionSql([string] $Product) {
    switch ($Product) {
        'studio' {
            # Studio's owner was its bundled server's superuser; its migrator makes every component's roles and the extensions it needs (citext).
            # The hosts' logins are made here first, which the migrator accepts (it makes them only when missing), so that the database admits them.
            $secrets = Join-Path $Roots.studio 'deploy/secrets'
            $login = 'LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE'
            (Get-RoleSql 'prism_owner' 'LOGIN SUPERUSER' (Read-Secret (Join-Path $secrets 'owner_password'))) +
            (Get-RoleSql 'prism_app' $login (Read-Secret (Join-Path $secrets 'app_password'))) +
            (Get-RoleSql 'prism_mgmt' $login (Read-Secret (Join-Path $secrets 'management_password'))) +
            (Get-DatabaseSql $DatabaseName.studio 'prism_owner' @('prism_app', 'prism_mgmt') -Vector)
        }
        'rag' {
            # Prism-RAG's owner was its bundled server's superuser; its hosts connect as the owner and take the role prism_rag_app.
            (Get-RoleSql 'prism_rag_owner' 'LOGIN SUPERUSER' (Read-Secret (Join-Path $Roots.rag 'deploy/compose/secrets/postgres_password'))) +
            (Get-DatabaseSql $DatabaseName.rag 'prism_rag_owner' -Vector)
        }
        'gateway' {
            # As products/Prism-Gateway/deploy/postgres/initdb/10-prism-roles.sh does on its own server.
            $settings = Read-ProductSecrets 'gateway' @('PRISM_OWNER_PASSWORD', 'PRISM_APP_PASSWORD')
            $db = $DatabaseName.gateway
            (Get-RoleSql 'prism_gateway_owner' 'NOLOGIN NOBYPASSRLS') +
            (Get-RoleSql 'prism_gateway_app' 'NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE') +
            (Get-RoleSql 'gateway_owner' 'LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE' $settings['PRISM_OWNER_PASSWORD'] @('prism_gateway_owner')) +
            (Get-RoleSql 'gateway_app' 'LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE' $settings['PRISM_APP_PASSWORD'] @('prism_gateway_app')) +
            (Get-DatabaseSql $db 'postgres' @('gateway_owner', 'gateway_app')) +
            @("GRANT CREATE ON DATABASE $db TO gateway_owner;")
        }
        'agents' {
            # As products/Prism-Agents/deploy/postgres/initdb/10-prism-roles.sh does on its own server.
            $settings = Read-ProductSecrets 'agents' @('PRISM_OWNER_PASSWORD', 'PRISM_APP_PASSWORD', 'PRISM_MANAGEMENT_PASSWORD')
            $db = $DatabaseName.agents
            $login = 'LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE'
            (Get-RoleSql 'prism_agents_owner' 'NOLOGIN NOBYPASSRLS') +
            (Get-RoleSql 'prism_agents_app' 'NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE') +
            (Get-RoleSql 'prism_agents_management' 'NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE') +
            (Get-RoleSql 'prism_workflow_owner' 'NOLOGIN') +
            (Get-RoleSql 'prism_workflow_app' 'NOLOGIN') +
            (Get-RoleSql 'agents_owner' $login $settings['PRISM_OWNER_PASSWORD'] @('prism_agents_owner', 'prism_workflow_owner')) +
            (Get-RoleSql 'agents_app' $login $settings['PRISM_APP_PASSWORD'] @('prism_agents_app', 'prism_workflow_app')) +
            (Get-RoleSql 'agents_management' $login $settings['PRISM_MANAGEMENT_PASSWORD'] @('prism_agents_management')) +
            (Get-DatabaseSql $db 'postgres' @('agents_owner', 'agents_app', 'agents_management')) +
            @("GRANT CREATE ON DATABASE $db TO prism_agents_owner, agents_owner;")
        }
        'workflow' {
            # The Workflow host's login was its bundled server's superuser, and owns the database; its migrator makes the schema's roles.
            (Get-RoleSql 'prism_workflow' 'LOGIN SUPERUSER' (Read-Secret (Join-Path $WorkflowSecrets 'db_password'))) +
            (Get-DatabaseSql $DatabaseName.workflow 'prism_workflow')
        }
    }
}

# The password file the Workflow host's connection string names, from its password, for any host (the suite's server is prism-postgres).
function Write-WorkflowPgpass {
    $password = Read-Secret (Join-Path $WorkflowSecrets 'db_password')
    [IO.File]::WriteAllText((Join-Path $WorkflowSecrets 'pgpass'), "*:5432:prism_workflow:prism_workflow:$password`n")
}

# The PostgreSQL server each product ran before the suite shared one: its container goes when the product next starts, its volume stays.
function Remove-RetiredDatabase([string] $Product) {
    $retired = switch ($Product) {
        'studio' { if ($StudioProfile -eq 'minimal') { @('prism-studio', 'db') } else { @('prism-studio-standard', 'db') } }
        'rag' { @($RagProject, 'postgres') }
        'gateway' { @('prism-gateway', 'postgres') }
        'agents' { @('prism-agents', 'postgres') }
        'workflow' { @('prism-workflow', 'postgres') }
    }
    $ids = @(docker ps --all --quiet --filter "label=com.docker.compose.project=$($retired[0])" --filter "label=com.docker.compose.service=$($retired[1])")
    if ($ids.Count -gt 0) {
        Write-Host "Removing $($retired[0])'s own PostgreSQL container ($($retired[1])); its volume is kept, unused."
        Invoke-Native 'docker rm' { docker rm --force @ids | Out-Null }
    }
}

# Points a product's own .env (Gateway, Agents) at the suite's image and port; their scripts read both from it.
function Set-ProductEnv([string] $Product) {
    $envFile = Join-Path $Roots[$Product] 'deploy/.env'
    if (-not (Test-Path $envFile)) { throw "$envFile is missing. Run ./deploy/deploy.ps1 init first." }
    switch ($Product) {
        'gateway' {
            Set-EnvFileValue $envFile 'PRISM_GATEWAY_IMAGE' $Image.Gateway
            Set-EnvFileValue $envFile 'PRISM_GATEWAY_PORT' $Port.gateway
        }
        'agents' {
            Set-EnvFileValue $envFile 'PRISM_AGENTS_IMAGE' $Image.AgentsHost
            Set-EnvFileValue $envFile 'PRISM_EXECUTOR_IMAGE' $Image.Executor
            Set-EnvFileValue $envFile 'PRISM_AGENTS_PORT' $Port.agents
        }
    }
}

function Get-Url([string] $Product) {
    switch ($Product) {
        'studio' { "http://localhost:$($Port.studio)" }
        'rag' { if ($RagMode -eq 'overlay') { "http://localhost:$($Port.studio)/context/<binding>/rag/v1 (through Studio)" } else { "http://localhost:$($Port.rag)" } }
        'gateway' { "http://127.0.0.1:$($Port.gateway)" }
        'agents' { "http://127.0.0.1:$($Port.agents)" }
        'workflow' { "http://localhost:$($Port.workflow)" }
    }
}

function Assert-LocalImages {
    $wanted = @()
    if ('workflow' -in $Selected) { $wanted += $Image.Migrator }
    if ($Images -ne 'local') {
        $missing = @($wanted | Where-Object { docker image inspect $_ *> $null; $LASTEXITCODE -ne 0 })
        if ($missing.Count -gt 0) { throw "Prism AI Workflow's migrator is built here, not published: run ./deploy/deploy.ps1 images -Products workflow -Images published." }
        return
    }
    if ('studio' -in $Selected) { $wanted += "prism-studio/prism-studio:$Version", "prism-studio/prism-studio-migrator:$Version" }
    if ($RagMode -ne 'none') { $wanted += "$($Image.RagPrefix)/prism-rag:$Version", "$($Image.RagPrefix)/prism-rag-migrator:$Version" }
    if ('gateway' -in $Selected) { $wanted += $Image.Gateway }
    if ('agents' -in $Selected) { $wanted += $Image.AgentsHost }
    if ('workflow' -in $Selected) { $wanted += $Image.Workflow }
    $missing = @($wanted | Where-Object { docker image inspect $_ *> $null; $LASTEXITCODE -ne 0 })
    if ($missing.Count -gt 0) {
        throw "These images are not on this machine: $($missing -join ', '). Run ./deploy/deploy.ps1 images, or use -Images published."
    }
}

# ------------------------------------------------------------------------------------------------------------------------------- verbs

switch ($Verb) {
    'init' {
        if (Test-Path $SuiteEnvFile) { Write-Host 'deploy/suite.env exists; kept as it is.' }
        else { Copy-Item (Join-Path $PSScriptRoot 'suite.env.example') $SuiteEnvFile; Write-Host 'Wrote deploy/suite.env (the version, the registry and the ports).' }
        # The suite's PostgreSQL: its superuser's password and its TLS certificates.
        Write-Host '--- database' -ForegroundColor Cyan
        Initialize-Database

        foreach ($product in $Selected) {
            Write-Host "--- $product" -ForegroundColor Cyan
            switch ($product) {
                # The database's passwords, the password file, the key ring's key and Prism-RAG's key-encryption key; each profile's .env.
                'studio' { & (Join-Path $Roots.studio 'deploy/secrets.ps1') }
                # What Prism-RAG's `admin compose init` writes, in its formats: the secrets, and each profile's .env from its example.
                'rag' {
                    $compose = Join-Path $Roots.rag 'deploy/compose'
                    $secrets = New-Item -ItemType Directory -Force (Join-Path $compose 'secrets')
                    foreach ($secret in @(@{ Name = 'postgres_password'; Bytes = 24 }, @{ Name = 'key_encryption_key'; Bytes = 32 })) {
                        $path = Join-Path $secrets $secret.Name
                        if (Test-Path $path) { Write-Host "Kept $path" }
                        else { [IO.File]::WriteAllText($path, (New-RandomBase64 $secret.Bytes)); Write-Host "Wrote $path" }
                    }
                    $envFile = Join-Path $compose 'minimal/.env'
                    if (-not (Test-Path $envFile)) { Copy-Item "$envFile.example" $envFile; Write-Host "Wrote $envFile" }
                    $models = Join-Path $compose 'minimal/models.env'
                    if (-not (Test-Path $models)) { Write-Host "Prism-RAG's model endpoints: copy $models.example to models.env and fill it in." }
                }
                'gateway' { & (Get-ProductScript 'gateway') init }
                'agents' { & (Get-ProductScript 'agents') init }
                # The Workflow host's database password, and the password file its connection string names.
                'workflow' {
                    New-Item -ItemType Directory -Force $WorkflowSecrets | Out-Null
                    $password = Join-Path $WorkflowSecrets 'db_password'
                    if (Test-Path $password) { Write-Host "Kept $password" }
                    else {
                        $value = New-RandomBase64 24
                        [IO.File]::WriteAllText($password, $value)
                        Write-Host "Wrote $password"
                    }
                    Write-WorkflowPgpass
                }
            }
        }
        Write-Host "Next: ./deploy/deploy.ps1 images (or -Images published), then ./deploy/deploy.ps1 up" -ForegroundColor Green
    }

    'images' {
        # With -Images published, up pulls the products' images; only the suite's own migrator of Prism AI Workflow is built here.
        if ($Images -ne 'local' -and 'workflow' -notin $Selected) { throw 'With -Images published, up pulls the images from the registry; there is nothing to build.' }
        foreach ($product in $Selected) {
            if ($Images -ne 'local' -and $product -ne 'workflow') { continue }
            Write-Host "--- $product" -ForegroundColor Cyan
            Push-Location $Roots[$product]
            try {
                switch ($product) {
                    'studio' { Invoke-Native "Studio's images" { ./build.ps1 images -Tag $Version } }
                    'rag' {
                        $built = (Select-Xml -Path Directory.Build.props -XPath '//VersionPrefix').Node.InnerText
                        if ($built -ne $Version) { throw "Prism-RAG's images take the version of its Directory.Build.props ($built), not $Version." }
                        Invoke-Native "Prism-RAG's images" { ./build.ps1 images }
                    }
                    'gateway' {
                        Invoke-Native "Prism Gateway's image" { ./build.ps1 image }
                        Invoke-Native 'docker tag' { docker tag prism-gateway:dev $Image.Gateway }
                    }
                    'agents' {
                        # The host's image restores Prism Gateway's and Prism AI Workflow's packages from Prism-Agents' local feed. Its
                        # gateway-feed and workflow-feed fill that feed, and also empty those packages from the global NuGet cache: run them
                        # only when the feed lacks them, and restore the lock-pinned Gateway packages afterwards.
                        $feed = Join-Path $Roots.agents 'build/local-feed'
                        foreach ($package in "PrismAI.Gateway.$Version.nupkg", "PrismAI.Workflow.$Version.nupkg") {
                            if (-not (Test-Path (Join-Path $feed $package))) {
                                throw "Prism-Agents' local feed lacks $package. Run its ./build.ps1 gateway-feed and workflow-feed first (see its README)."
                            }
                        }
                        # Building writes each image's lock under images/; those committed locks are the release's record, so a deployment's
                        # build puts back any it found unchanged.
                        $locks = @('images/executor/image.lock.json', 'images/host/image.lock.json')
                        $clean = @($locks | Where-Object { git diff --quiet -- $_; $LASTEXITCODE -eq 0 })
                        try {
                            Invoke-Native "Prism-Agents' executor image" { ./build.ps1 executor-image -Version $Version }
                            Invoke-Native "Prism-Agents' host image" { ./build.ps1 host-image -Version $Version }
                        } finally {
                            if ($clean.Count -gt 0) { git checkout -- @clean }
                        }
                        Invoke-Native 'docker tag' { docker tag prism-agents/executor:dev-amd64 $Image.Executor }
                        Invoke-Native 'docker tag' { docker tag prism-agents/host:dev-amd64 $Image.AgentsHost }
                    }
                    'workflow' {
                        $feed = Join-Path $Roots.gateway 'build/local-feed'
                        if ($Images -eq 'local') {
                            Invoke-Native "Prism AI Workflow's image" { docker build --build-context "gateway-feed=$feed" -t $Image.Workflow . }
                        }
                        $migrator = Join-Path $PSScriptRoot 'workflow/migrator'
                        Invoke-Native "Prism AI Workflow's migrator" {
                            docker build -f (Join-Path $migrator 'Dockerfile') --build-context "migrator=$migrator" --build-context "gateway-feed=$feed" -t $Image.Migrator .
                        }
                    }
                }
            } finally { Pop-Location }
        }
        Write-Host "Images built for $Version. Next: ./deploy/deploy.ps1 up" -ForegroundColor Green
    }

    'up' {
        if (-not (Test-Path $SuiteEnvFile)) { throw 'deploy/suite.env is missing. Run ./deploy/deploy.ps1 init first.' }
        Assert-LocalImages
        # The suite's PostgreSQL first, then each product's logins and database on it, before any product's migration.
        Start-Database
        foreach ($product in @('gateway', 'agents', 'workflow', 'rag', 'studio')) {
            if ($product -notin $Selected) { continue }
            if ($product -eq 'rag' -and $RagMode -ne 'standalone') { continue }
            Invoke-DatabaseSql "The database of $product" (Get-ProvisionSql $product)
        }
        foreach ($product in @('gateway', 'agents', 'workflow', 'rag', 'studio')) {
            if ($product -notin $Selected) { continue }
            if ($product -eq 'rag' -and $RagMode -ne 'standalone') { continue }
            Write-Host "--- $product" -ForegroundColor Cyan
            Remove-RetiredDatabase $product
            switch ($product) {
                { $_ -in 'gateway', 'agents' } {
                    Set-ProductEnv $product
                    Invoke-ProductScript $product 'up' @{ Timeout = $Timeout }
                }
                'workflow' {
                    Write-WorkflowPgpass
                    Use-Environment (Get-WorkflowEnvironment) { Invoke-Compose @($WorkflowCompose) @('up', '-d', '--wait', '--wait-timeout', "$Timeout") }
                    Wait-Ready 'Prism AI Workflow' "$(Get-Url 'workflow')/health/ready"
                }
                'rag' {
                    Use-Environment (Get-RagEnvironment) { Invoke-Compose (Get-RagFiles) @('up', '-d', '--wait', '--wait-timeout', "$Timeout") $RagProject }
                    Wait-Ready 'Prism-RAG' "http://localhost:$($Port.rag)/health/ready"
                }
                'studio' {
                    Use-Environment (Get-StudioEnvironment) { Invoke-Compose (Get-StudioFiles) @('up', '-d', '--wait', '--wait-timeout', "$Timeout") }
                    Wait-Ready 'Prism AI Studio' "$(Get-Url 'studio')/health/ready"
                    if ($StudioProfile -eq 'minimal') {
                        Write-Host "The first operator's one-time code is in Studio's log: ./deploy/deploy.ps1 logs -Products studio -Service studio"
                    }
                }
            }
        }
        Write-Host ''
        foreach ($product in $Selected) { Write-Host ("{0,-9} {1}" -f $product, (Get-Url $product)) }
    }

    'down' {
        if ($Volumes -and -not $Force) { throw 'down -Volumes deletes the databases, files and models. Add -Force to confirm.' }
        $composeDown = @('down', '--remove-orphans') + $(if ($Volumes) { @('--volumes') } else { @() })
        foreach ($product in @('studio', 'rag', 'workflow', 'agents', 'gateway')) {
            if ($product -notin $Selected) { continue }
            if ($product -eq 'rag' -and $RagMode -ne 'standalone') { continue }
            Write-Host "--- $product" -ForegroundColor Cyan
            switch ($product) {
                'studio' { Use-Environment (Get-StudioEnvironment) { Invoke-Compose (Get-StudioFiles) $composeDown } }
                'rag' { Use-Environment (Get-RagEnvironment) { Invoke-Compose (Get-RagFiles) $composeDown $RagProject } }
                'workflow' { Use-Environment (Get-WorkflowEnvironment) { Invoke-Compose @($WorkflowCompose) $composeDown } }
                { $_ -in 'gateway', 'agents' } {
                    if (-not (Test-Path (Join-Path $Roots[$product] 'deploy/.env'))) { Write-Host 'Not initialised; nothing to stop.'; continue }
                    if ($Volumes) { Invoke-ProductScript $product 'down' @{ Volumes = $true; Force = $true } } else { Invoke-ProductScript $product 'down' }
                }
            }
        }
        # The suite's PostgreSQL stops with the whole suite. For some products, -Volumes deletes their databases on it and leaves the others'.
        if ($Selected.Count -eq $Order.Count) {
            Write-Host '--- database' -ForegroundColor Cyan
            Invoke-Compose @($DatabaseCompose) $composeDown
        } elseif ($Volumes) {
            $databases = @($Selected | Where-Object { -not ($_ -eq 'rag' -and $RagMode -ne 'standalone') } | ForEach-Object { $DatabaseName[$_] })
            if (-not (Test-DatabaseRunning)) { Write-Warning "The suite's PostgreSQL is not running: the databases $($databases -join ', ') are kept." }
            else {
                Write-Host "--- database: deleting $($databases -join ', ')" -ForegroundColor Cyan
                Invoke-DatabaseSql 'Deleting the databases' @($databases | ForEach-Object { "DROP DATABASE IF EXISTS $_ WITH (FORCE);" })
            }
        }
    }

    'status' {
        Write-Host '--- database' -ForegroundColor Cyan
        Invoke-Compose @($DatabaseCompose) @('ps', '--all')
        foreach ($product in $Selected) {
            if ($product -eq 'rag' -and $RagMode -eq 'overlay') { Write-Host '--- rag: inside Studio''s project (see studio)' -ForegroundColor Cyan; continue }
            Write-Host "--- $product" -ForegroundColor Cyan
            switch ($product) {
                'studio' { Use-Environment (Get-StudioEnvironment) { Invoke-Compose (Get-StudioFiles) @('ps', '--all') } }
                'rag' { Use-Environment (Get-RagEnvironment) { Invoke-Compose (Get-RagFiles) @('ps', '--all') $RagProject } }
                'workflow' { Use-Environment (Get-WorkflowEnvironment) { Invoke-Compose @($WorkflowCompose) @('ps', '--all') } }
                { $_ -in 'gateway', 'agents' } {
                    if (-not (Test-Path (Join-Path $Roots[$product] 'deploy/.env'))) { Write-Host 'Not initialised.'; continue }
                    Invoke-ProductScript $product 'status'
                }
            }
            if ($product -in 'studio', 'rag', 'workflow') {
                $url = if ($product -eq 'rag') { "http://localhost:$($Port.rag)/health/ready" } else { "$(Get-Url $product)/health/ready" }
                Write-Host ("Readiness: {0}" -f $(if (Test-Ready $url) { 'ready' } else { "no answer from $url" }))
            }
        }
    }

    'logs' {
        if ($Selected.Count -ne 1) { throw 'logs needs one product: -Products studio, rag, gateway, agents or workflow.' }
        $product = $Selected[0]
        $arguments = @('logs', '--tail', '200') + $(if ($Follow) { @('--follow') } else { @() }) + $(if ($Service) { @($Service) } else { @() })
        switch ($product) {
            'studio' { Use-Environment (Get-StudioEnvironment) { Invoke-Compose (Get-StudioFiles) $arguments } }
            'rag' {
                # Prism-RAG runs either as services of a minimal Studio's project or as its own project, by how it was started.
                $inStudio = @(docker ps --quiet --filter 'label=com.docker.compose.service=prism-rag' --filter 'label=com.docker.compose.project=prism-studio').Count -gt 0
                if (-not $inStudio) { Use-Environment (Get-RagEnvironment) { Invoke-Compose (Get-RagFiles) $arguments $RagProject } }
                else {
                    $RagMode = 'overlay'
                    $Selected = @('studio', 'rag')
                    if (-not $Service) { $arguments += 'prism-rag' }
                    Use-Environment (Get-StudioEnvironment) { Invoke-Compose (Get-StudioFiles) $arguments }
                }
            }
            'workflow' { Use-Environment (Get-WorkflowEnvironment) { Invoke-Compose @($WorkflowCompose) $arguments } }
            { $_ -in 'gateway', 'agents' } {
                $forward = @{}
                if ($Service) { $forward['Service'] = $Service }
                if ($Follow) { $forward['Follow'] = $true }
                Invoke-ProductScript $product 'logs' $forward
            }
        }
    }

    'urls' { foreach ($product in $Selected) { Write-Host ("{0,-9} {1}" -f $product, (Get-Url $product)) } }
}
