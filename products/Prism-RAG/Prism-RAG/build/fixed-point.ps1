#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Builds the archive of the platform's fixed point (work package C0.2 of the context layer's plan).

.DESCRIPTION
    The platform as built is tagged prism-rag-platform-fixed-point and is not released (the owner's decision 1,
    taken on 2026-12-26). The components that took code from it (Prism Gateway, Prism-Agents, Prism AI Studio) check
    their parity against one tag and one archive. This script extracts, from the tagged tree, the sources those checks
    need, and writes a manifest with the SHA-256 of each file:

      - tests/PrismRag.Conformance: every conformance kit (TCK-*)
      - tests/PrismRag.Models.Tests and tests/PrismRag.Plugins.Models.*.Tests: the model gateway's tests
      - tests/PrismRag.SandboxExecutor.Tests and tests/PrismRag.Plugins.Sandbox.Tests: the sandbox escape tests
      - tests/PrismRag.Infrastructure.Tests/Http: the outbound guard's test vectors

    The archive goes to artifacts/fixed-point/ (not committed: it is rebuilt from the tag at any time).

.EXAMPLE
    ./build/fixed-point.ps1
    ./build/fixed-point.ps1 -Tag prism-rag-platform-fixed-point -Output artifacts/fixed-point
#>
[CmdletBinding()]
param(
    [string]$Tag = 'prism-rag-platform-fixed-point',
    [string]$Output
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$solutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Output) { $Output = Join-Path $solutionRoot 'artifacts/fixed-point' }

$repositoryRoot = (& git -C $solutionRoot rev-parse --show-toplevel).Trim()
$prefix = [System.IO.Path]::GetRelativePath($repositoryRoot, $solutionRoot).Replace('\', '/').TrimEnd('/') + '/'
$commit = (& git -C $repositoryRoot rev-list -n 1 $Tag 2>$null)
if ($LASTEXITCODE -ne 0 -or -not $commit) { throw "The tag '$Tag' does not exist. Create it on the commit recorded by C0.1." }
$commit = $commit.Trim()

# Which paths of the tagged tree are archived.
$include = @(
    'tests/PrismRag.Conformance/',
    'tests/PrismRag.Models.Tests/',
    'tests/PrismRag.Plugins.Models.',
    'tests/PrismRag.SandboxExecutor.Tests/',
    'tests/PrismRag.Plugins.Sandbox.Tests/',
    'tests/PrismRag.Infrastructure.Tests/Http/'
)

$all = & git -C $repositoryRoot ls-tree -r --name-only $commit -- "$($prefix)tests"
$files = @($all | Where-Object {
        $relative = $_.Substring($prefix.Length)
        ($include | Where-Object { $relative.StartsWith($_, [StringComparison]::Ordinal) }) -and
        $relative -notmatch '/(bin|obj)/' -and $relative -notlike '*packages.lock.json'
    } | Sort-Object)
if ($files.Count -eq 0) { throw "No file of the archive was found at $Tag." }

if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Output | Out-Null

$sha = [System.Security.Cryptography.SHA256]::Create()
$entries = foreach ($file in $files) {
    $relative = $file.Substring($prefix.Length)
    $target = Join-Path $Output $relative
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    # git show writes the blob's bytes exactly as committed.
    $process = Start-Process -FilePath git -ArgumentList @('-C', $repositoryRoot, 'show', "$($commit):$file") -RedirectStandardOutput $target -NoNewWindow -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "git show failed for $file" }
    $hash = [Convert]::ToHexString($sha.ComputeHash([System.IO.File]::ReadAllBytes($target))).ToLowerInvariant()
    [ordered]@{ path = $relative; sha256 = $hash }
}

$kits = @($files | Where-Object { $_ -like "$($prefix)tests/PrismRag.Conformance/*.cs" } | ForEach-Object {
        $text = & git -C $repositoryRoot show "$($commit):$_"
        [regex]::Matches(($text -join "`n"), 'TCK-[A-Z0-9-]+') | ForEach-Object Value
    } | Sort-Object -Unique)

$manifest = [ordered]@{
    tag     = $Tag
    commit  = $commit
    created = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    kits    = $kits
    files   = @($entries)
}
$manifestPath = Join-Path $Output 'manifest.json'
[System.IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), [System.Text.UTF8Encoding]::new($false))
Write-Host "fixed-point: $($files.Count) files and $($kits.Count) kits from $Tag ($($commit.Substring(0, 10))) in $Output"
