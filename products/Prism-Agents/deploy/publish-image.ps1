#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Builds the image of the reference host of Prism-Agents (and, with -Executor, the executor's), and pushes it to GitHub Container Registry only
    when asked to with -Push.

.DESCRIPTION
    Builds images/host/Dockerfile (the host, the prism-agents tool and the operator console) from the folder Prism-Agents, with the suite's licence
    from the root of the repository, two folders above, as the named context `suite`, stamped with the version and the commit, and tags it <Image>:<version> and, unless
    -NoLatest, <Image>:latest. Every base is pinned by digest in the Dockerfile. With -Executor it also builds images/executor/Dockerfile as
    <ExecutorImage>:<version> (and :latest). The images go to this machine's image store, where deploy/compose.yaml finds them under the names
    .env gives (PRISM_AGENTS_IMAGE, PRISM_EXECUTOR_IMAGE).

    Nothing is pushed unless -Push is given. Then the script logs in to the registry with the GitHub CLI's token (gh auth refresh -s
    write:packages), which goes to docker on standard input and is never printed or put on a command line, and pushes each tag.

    The build needs Prism Gateway's and Prism AI Workflow's packages in build/local-feed: ./build.ps1 gateway-feed; ./build.ps1 workflow-feed.

.EXAMPLE
    ./deploy/publish-image.ps1                          # build and tag ghcr.io/oss-brewers/prism-agents-host:<version> and :latest; no push
    ./deploy/publish-image.ps1 -Executor                # the executor's image too
    ./deploy/publish-image.ps1 -Version 1.0.0 -Push     # build, then push both tags
#>
[CmdletBinding()]
param(
    # The image's version tag; by default the <Version> of Directory.Build.props.
    [string] $Version,
    [string] $Image = 'ghcr.io/oss-brewers/prism-agents-host',
    # Also build the executor service's image (images/executor).
    [switch] $Executor,
    [string] $ExecutorImage = 'ghcr.io/oss-brewers/prism-agents-executor',
    # Do not move :latest (for a pre-release or a rebuild of an older version).
    [switch] $NoLatest,
    # Log in and push the tags. Without it, nothing leaves this machine.
    [switch] $Push
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Invoke-Native([string] $What, [scriptblock] $Body) {
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE" }
}

if (-not $Version) {
    # By XPath: most property groups have no Version, and enumerating the property over them throws under a caller's strict mode.
    $Version = [string](([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version')?.InnerText)
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not a version such as 1.0.0 or 1.0.0-alpha.1." }
foreach ($package in 'PrismAI.Gateway.*.nupkg', 'PrismAI.Workflow.*.nupkg') {
    if (-not (Get-ChildItem (Join-Path $root 'build/local-feed') -Filter $package -ErrorAction SilentlyContinue)) {
        throw "build/local-feed has no $($package): run ./build.ps1 gateway-feed and ./build.ps1 workflow-feed first."
    }
}

$revision = (git -C $root rev-parse HEAD 2>$null)
if (-not $revision) { $revision = '' }
$dirty = (git -C $root status --porcelain -- . 2>$null)
if ($dirty) { Write-Warning "The working tree has uncommitted changes: the image's revision label ($revision) will not describe it exactly." }

$builds = @([pscustomobject]@{ Name = 'host'; Image = $Image; Dockerfile = 'images/host/Dockerfile' })
if ($Executor) { $builds += [pscustomobject]@{ Name = 'executor'; Image = $ExecutorImage; Dockerfile = 'images/executor/Dockerfile' } }

$pushes = @()
foreach ($build in $builds) {
    $tags = @("$($build.Image):$Version")
    if (-not $NoLatest) { $tags += "$($build.Image):latest" }
    $tagArguments = @($tags | ForEach-Object { '-t', $_ })
    Write-Host "Building $($tags -join ', ') from $(if ($revision) { $revision } else { 'no commit' })"
    Invoke-Native "docker buildx build ($($build.Name))" {
        docker buildx build -f (Join-Path $root $build.Dockerfile) --build-context "suite=$(Join-Path $root '../..')" @tagArguments `
            --build-arg "VERSION=$Version" --build-arg "SOURCE_REVISION=$revision" --load $root
    }
    $pushes += $tags
}

if (-not $Push) { Write-Host "Built $($pushes -join ', '); not pushed (add -Push to push)." -ForegroundColor Green; return }

$registry = ($Image -split '/')[0]
$user = (gh api user --jq .login)
if ($LASTEXITCODE -ne 0 -or -not $user) { throw 'The GitHub CLI is not signed in: run gh auth login, then gh auth refresh -s write:packages.' }
Write-Host "Logging in to $registry as $user"
Invoke-Native 'docker login' { gh auth token | docker login $registry --username $user --password-stdin }
try {
    foreach ($tag in $pushes) {
        Write-Host "Pushing $tag"
        Invoke-Native "docker push $tag" { docker push $tag }
    }
} finally {
    docker logout $registry | Out-Null
}
Write-Host "Pushed: $($pushes -join ', ')" -ForegroundColor Green
Write-Host "A new package is private: make it public, if it should be, in its settings on GitHub."
