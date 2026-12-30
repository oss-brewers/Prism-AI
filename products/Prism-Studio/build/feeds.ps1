# Fills the three local feeds of Prism AI Studio (implementation/00-solution-structure-and-bootstrap.md, sections 3 and 7) from the
# components in the same repository, until they are published:
#   build/feeds/gateway   Prism Gateway's packages     (its solution packed; the packages Prism Gateway commits in build/local-feed for
#                                                       locked restores take the place of their fresh twins, so the repository restores one
#                                                       set of bytes)
#   build/feeds/workflow  Prism AI Workflow's packages (built, then packed without a build, as Prism-Agents' workflow-feed does)
#   build/feeds/agents    Prism-Agents' packages       (its own build.ps1 pack-local, after its feed has these Gateway and Workflow packages
#                                                       and Prism-RAG's client, from its own build.ps1 rag-feed)
# Each feed is emptied first, and the copies of an earlier pack at the same version are dropped from the global packages folder, so that the
# next restore takes these. Nothing is written inside the components' trees but their own ignored build output.
param([ValidateSet('all', 'gateway', 'workflow', 'agents')] [string] $Only = 'all')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$products = Split-Path $root -Parent
$global = $env:NUGET_PACKAGES ?? (Join-Path $HOME '.nuget/packages')

function Invoke-Native([string] $Name, [scriptblock] $Body) {
    Write-Host "--- $Name"
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit code $LASTEXITCODE)." }
}

function Publish-Feed([string] $Name, [string] $Source, [string] $Prefix) {
    $feed = Join-Path $root "build/feeds/$Name"
    Remove-Item $feed -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $feed | Out-Null
    $packages = @(Get-ChildItem $Source -Filter "$Prefix*.nupkg" | Where-Object { $_.Name -notlike '*.symbols.nupkg' })
    if ($packages.Count -eq 0) { throw "No $Prefix packages in $Source." }
    $packages | Copy-Item -Destination $feed
    foreach ($package in $packages) {
        if ($package.BaseName -match '^(?<id>.+?)\.(?<version>\d+\.\d+\.\d+.*)$') {
            Remove-Item (Join-Path $global "$($Matches.id.ToLowerInvariant())/$($Matches.version)") -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    Write-Host "$($packages.Count) $Prefix package(s) in build/feeds/$Name"
}

if ($Only -in 'all', 'gateway') {
    $gateway = Join-Path $products 'Prism-Gateway'
    $staging = Join-Path $root 'build/feeds/.gateway'
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
    # Not its pack-local, which writes into build/local-feed, where Prism Gateway commits the packages that lock files pin.
    Invoke-Native 'pack Prism Gateway' { dotnet pack (Join-Path $gateway 'Prism.Gateway.slnx') -c Release -o $staging --nologo -v q }
    $committed = @(git -C $gateway ls-files -- 'build/local-feed/*.nupkg')
    foreach ($package in $committed) { Copy-Item (Join-Path $gateway $package) $staging -Force }
    if ($committed.Count -gt 0) { Write-Host "$($committed.Count) committed Prism Gateway package(s) in place of their fresh pack" }
    Publish-Feed 'gateway' $staging 'PrismAI.Gateway'
    Remove-Item $staging -Recurse -Force
}
if ($Only -in 'all', 'workflow') {
    $workflow = Join-Path $products 'Prism-Workflow'
    $staging = Join-Path $root 'build/feeds/.workflow'
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-Native 'build Prism AI Workflow' { dotnet build (Join-Path $workflow 'Prism.Workflows.slnx') -c Release --nologo -v q }
    Invoke-Native 'pack Prism AI Workflow' { dotnet pack (Join-Path $workflow 'Prism.Workflows.slnx') -c Release --no-build -o $staging --nologo -v q }
    Publish-Feed 'workflow' $staging 'PrismAI.Workflow'
    Remove-Item $staging -Recurse -Force
}
if ($Only -in 'all', 'agents') {
    $agents = Join-Path $products 'Prism-Agents'
    # Prism-Agents restores from its own build/local-feed: the Gateway and Workflow packages of Studio's feeds (not its gateway-feed and
    # workflow-feed, which would pack them again), and Prism-RAG's client from its rag-feed.
    $agentsFeed = Join-Path $agents 'build/local-feed'
    New-Item -ItemType Directory -Force -Path $agentsFeed | Out-Null
    foreach ($name in 'gateway', 'workflow') {
        $from = Join-Path $root "build/feeds/$name"
        $packages = @(Get-ChildItem $from -Filter '*.nupkg' -ErrorAction SilentlyContinue)
        if ($packages.Count -eq 0) { throw "build/feeds/$name is empty: run ./build.ps1 feeds (Prism-Agents' packages need it)." }
        $prefix = if ($name -eq 'gateway') { 'PrismAI.Gateway' } else { 'PrismAI.Workflow' }
        Get-ChildItem $agentsFeed -Filter "$prefix*.nupkg" | Remove-Item -Force
        $packages | Copy-Item -Destination $agentsFeed
    }
    Invoke-Native "Prism-RAG's client for Prism-Agents" { & (Join-Path $agents 'build.ps1') rag-feed }
    Invoke-Native 'pack Prism-Agents' { & (Join-Path $agents 'build.ps1') pack-local }
    Publish-Feed 'agents' (Join-Path $agents 'build/local-feed') 'PrismAI.Agents'
}
