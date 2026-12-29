# Fills the three local feeds of Prism AI Studio (implementation/00-solution-structure-and-bootstrap.md, sections 3 and 7) from the
# components in the same repository, until they are published:
#   build/feeds/gateway   Prism Gateway's packages     (its own build.ps1 pack-local)
#   build/feeds/workflow  Prism AI Workflow's packages (built, then packed without a build, as Prism-Agents' workflow-feed does)
#   build/feeds/agents    Prism-Agents' packages       (its own build.ps1 pack-local)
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
    Invoke-Native 'pack Prism Gateway' { & (Join-Path $gateway 'build.ps1') pack-local }
    Publish-Feed 'gateway' (Join-Path $gateway 'build/local-feed') 'PrismAI.Gateway'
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
    Invoke-Native 'pack Prism-Agents' { & (Join-Path $agents 'build.ps1') pack-local }
    Publish-Feed 'agents' (Join-Path $agents 'build/local-feed') 'PrismAI.Agents'
}
