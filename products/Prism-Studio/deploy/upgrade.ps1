#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Upgrades a Compose deployment of Prism AI Studio to another version, in the order of L11, section 7.4, or rolls it back (T12.4).

.DESCRIPTION
    ./deploy/upgrade.ps1 -Deployment standard -To 1.1.0                 the migrator of 1.1.0, then runtime, then studio (design and apps)
    ./deploy/upgrade.ps1 -Deployment standard -To 1.0.0 -Rollback       studio, then runtime, at 1.0.0; the migrator is not run (within a minor version
                                                                     a migration only adds, so the older hosts accept the newer schema)
    ./deploy/upgrade.ps1 -Deployment minimal -To 1.1.0                  the migrator, then the one container

    1. The migrator of the new version applies every component's migrations and Studio's, under the suite's lock.
    2. The runtime instances are replaced: a new runtime pack builds the plans of this version and of the two minor versions before it, so it serves
       every live version.
    3. The studio instances (design, apps, scheduler, channels) are replaced: from here on publications write the new plan versions, which only the
       new runtime reads; that is why runtime goes first.
    4. Afterwards, `prism-studio admin plans --unsupported-in-next` lists the live versions whose plan version the next release drops.

    A rollback reverses steps 3 and 2. Plans published by the new studio in between stay readable by the new runtime only; step 4's command, run
    with the old version, lists them.

    Compose replaces the instances of one service together, each waiting for its successor's health check; runs are durable in PostgreSQL, so a
    run in progress continues on the new instances. Kubernetes (deploy/scale) replaces them one at a time (maxUnavailable 0) in the same order.
    The variables of the deployment (.env, PRISM_STUDIO_SECRETS, COMPOSE_PROJECT_NAME) are those of its `up`; -To sets PRISM_STUDIO_VERSION.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('minimal', 'standard')] [string] $Deployment,
    [Parameter(Mandatory)] [string] $To,
    [switch] $Rollback,
    # Overlays the deployment was started with, after its profile's file.
    [string[]] $Overlay = @()
)
$ErrorActionPreference = 'Stop'

$files = @('-f', (Join-Path $PSScriptRoot "$Deployment/compose.yaml")) + ($Overlay | ForEach-Object { '-f', $_ })
$env:PRISM_STUDIO_VERSION = $To
$hosts = $Deployment -eq 'standard' ? @('runtime', 'studio') : @('studio')
if ($Rollback) { [array]::Reverse($hosts) }

function Invoke-Compose([string[]] $Arguments) {
    docker compose @files @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "docker compose $($Arguments -join ' ') failed (exit code $LASTEXITCODE)." }
}

if (-not $Rollback) {
    Write-Host "==> 1. the migrator of $To"
    Invoke-Compose @('run', '--rm', '--no-deps', 'migrate')
}

$step = $Rollback ? 1 : 2
foreach ($service in $hosts) {
    Write-Host "==> $step. $service at $To"
    Invoke-Compose @('up', '-d', '--no-deps', '--wait', '--wait-timeout', '300', $service)
    $step++
}

if ($Rollback) {
    Write-Host "Rolled back to $To. Plans published by the newer version since the upgrade are listed by 'prism-studio admin plans --unsupported-in-next' of $To."
}
else {
    Write-Host "Upgraded to $To. Run 'prism-studio admin plans --unsupported-in-next' to list the live versions to republish before the next release."
}
