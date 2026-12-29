<#
.SYNOPSIS
    Packs Prism Gateway into ../../Prism-Gateway/build/local-feed, the feed nuget.config names for PrismAI.Gateway.*.
.DESCRIPTION
    Prism-RAG takes its models from Prism Gateway, as packages and not as project references (work packages C0.6 and
    C2.1 of the context layer's plan), as Prism AI Workflow and Prism-Agents do. The 1.0.0 packages Prism-RAG's lock files
    pin are committed in the feed, because every pack embeds its commit and a repack never matches the locks' content
    hashes; this script packs only when the feed is empty. After the gateway changes, delete the packages, run this, delete
    their folders from the NuGet cache (a package already there with the same version is not replaced), run
    ./build.ps1 restore -Update, and commit the new packages with the lock files.
.EXAMPLE
    ./build/gateway-feed.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$gateway = Join-Path $PSScriptRoot '../../../Prism-Gateway'
$feed = Join-Path $gateway 'build/local-feed'
if ((Test-Path $feed) -and (Get-ChildItem $feed -Filter 'PrismAI.Gateway.Abstractions.*.nupkg' -ErrorAction SilentlyContinue)) {
    Write-Host "Prism Gateway's packages are already in $feed; delete them to repack."
}
else {
    $script = Join-Path $gateway 'build.ps1'
    if (-not (Test-Path $script)) { throw "Prism Gateway is not at $gateway." }
    & $script pack-local
    if ($LASTEXITCODE -ne 0) { throw "Packing Prism Gateway failed with exit code $LASTEXITCODE." }
}
Get-ChildItem $feed -Filter 'PrismAI.Gateway*.nupkg' | ForEach-Object { Write-Host "  $($_.Name)" }
