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
    stacks are the products' own hosts, for use apart from Studio. Each product keeps its own database. The ports are in deploy/suite.env.

    Verbs:
      init      Writes deploy/suite.env and each product's secrets and settings, each only if absent (the products' own init steps).
      images    Builds the products' images from the source at this commit, tagged with the suite's version (local images).
      up        Starts the products and waits until each is ready. Prism-Agents, Gateway and Workflow first, then Prism-RAG, then Studio.
      down      Stops them, Studio first. With -Volumes -Force it also deletes their data.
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
    $files = @(Join-Path $folder 'compose.yaml')
    if ($RagMode -eq 'overlay') { $files += Join-Path $folder 'compose.context.yaml' }
    if ($RagMode -eq 'standalone' -and $StudioProfile -eq 'standard' -and 'studio' -in $Selected) { $files += $StudioRagOverlay }
    return $files
}

function Get-StudioEnvironment {
    $variables = [ordered]@{
        PRISM_STUDIO_IMAGE_PREFIX = $Image.StudioPrefix
        PRISM_STUDIO_VERSION      = $Version
        PRISM_STUDIO_HTTP_PORT    = $Port.studio
        PRISM_STUDIO_PUBLIC_URL   = "http://localhost:$($Port.studio)"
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
    $files = @(Join-Path $Roots.rag 'deploy/compose/minimal/compose.yaml')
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
                        [IO.File]::WriteAllText((Join-Path $WorkflowSecrets 'pgpass'), "postgres:5432:prism_workflow:prism_workflow:$value`n")
                        Write-Host "Wrote $password and pgpass"
                    }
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
        foreach ($product in @('gateway', 'agents', 'workflow', 'rag', 'studio')) {
            if ($product -notin $Selected) { continue }
            if ($product -eq 'rag' -and $RagMode -ne 'standalone') { continue }
            Write-Host "--- $product" -ForegroundColor Cyan
            switch ($product) {
                { $_ -in 'gateway', 'agents' } {
                    Set-ProductEnv $product
                    & (Get-ProductScript $product) up -Timeout $Timeout
                }
                'workflow' {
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
                    if ($Volumes) { & (Get-ProductScript $product) down -Volumes -Force } else { & (Get-ProductScript $product) down }
                }
            }
        }
    }

    'status' {
        foreach ($product in $Selected) {
            if ($product -eq 'rag' -and $RagMode -eq 'overlay') { Write-Host '--- rag: inside Studio''s project (see studio)' -ForegroundColor Cyan; continue }
            Write-Host "--- $product" -ForegroundColor Cyan
            switch ($product) {
                'studio' { Use-Environment (Get-StudioEnvironment) { Invoke-Compose (Get-StudioFiles) @('ps', '--all') } }
                'rag' { Use-Environment (Get-RagEnvironment) { Invoke-Compose (Get-RagFiles) @('ps', '--all') $RagProject } }
                'workflow' { Use-Environment (Get-WorkflowEnvironment) { Invoke-Compose @($WorkflowCompose) @('ps', '--all') } }
                { $_ -in 'gateway', 'agents' } {
                    if (-not (Test-Path (Join-Path $Roots[$product] 'deploy/.env'))) { Write-Host 'Not initialised.'; continue }
                    & (Get-ProductScript $product) status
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
                & (Get-ProductScript $product) logs @forward
            }
        }
    }

    'urls' { foreach ($product in $Selected) { Write-Host ("{0,-9} {1}" -f $product, (Get-Url $product)) } }
}
