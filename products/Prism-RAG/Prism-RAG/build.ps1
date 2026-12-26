#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Runs a build target. Developers and CI call the same targets.

.EXAMPLE
    ./build.ps1                 lists the targets
    ./build.ps1 restore
    ./build.ps1 verify
    ./build.ps1 test-unit -Project PrismRag.SharedKernel.Tests
    ./build.ps1 format -Fix
    ./build.ps1 restore -Update   re-resolves packages and rewrites the lock files
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Target = 'help',

    # Limits a test target to one test project (the project name, not a path).
    [string]$Project,

    # Limits a target to several projects.
    [string[]]$Projects,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    # Verify only, change nothing (status, notices); judge the reports that are there (mutation).
    [switch]$Check,

    # Apply fixes instead of reporting them (format).
    [switch]$Fix,

    # Re-resolve packages and rewrite the lock files (restore).
    [switch]$Update,

    # Limit to what changed since the merge base (test-conformance, mutation).
    [switch]$Changed,

    # Run the pull-request subset (test-e2e).
    [switch]$Smoke,

    # Run one part of each project, such as 2-of-4 (mutation).
    [string]$Part
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$solutionRoot = $PSScriptRoot
$targetsDirectory = Join-Path $solutionRoot 'build/targets'

# Every target of the plan, in the order of implementation document 00, section 6, with the work package
# that delivers it. A target exists once build/targets/<name>.ps1 exists.
$targets = [ordered]@{
    'restore'          = @{ Does = 'Restore NuGet packages in locked mode, local tools and npm packages'; From = 'WP-0.1' }
    'build'            = @{ Does = 'Build the solution with warnings as errors, then the web client'; From = 'WP-0.1' }
    'format'           = @{ Does = 'Verify formatting of C# and web sources (-Fix applies it)'; From = 'WP-0.1' }
    'web-lint'         = @{ Does = 'ESLint and TypeScript type-check of the web workspaces'; From = 'WP-0.1' }
    'web-client-check' = @{ Does = 'Fail when the generated API types differ from openapi/v1.json'; From = 'WP-0.1' }
    'web-test'         = @{ Does = 'Vitest with coverage for the web workspaces'; From = 'WP-0.1' }
    'web-build'        = @{ Does = 'Production build of the web client with the bundle-size budget'; From = 'WP-0.1' }
    'test-unit'        = @{ Does = 'Unit tests with coverage, then web-test'; From = 'WP-0.1' }
    'test-component'   = @{ Does = 'Component tests'; From = 'WP-0.2' }
    'test-conformance' = @{ Does = 'Conformance kits (-Changed: only plugins changed since the merge base)'; From = 'WP-0.2' }
    'test-integration' = @{ Does = 'Integration tests on real infrastructure'; From = 'WP-0.2' }
    'test-e2e'         = @{ Does = 'End-to-end journeys through the public API (-Smoke: pull-request subset)'; From = 'WP-0.2' }
    'test-security'    = @{ Does = 'Isolation, authorization and injection suites'; From = 'WP-0.2' }
    'test-chaos'       = @{ Does = 'Hosts and dependencies killed, paused and cut off during work: no work lost or done twice'; From = 'WP-6.17' }
    'test-load'        = @{ Does = 'Load scenarios and benchmarks gated on the NFR targets (PRISM_RAG_LOAD_PROFILE)'; From = 'WP-9.9' }
    'test-soak'        = @{ Does = 'Mixed workload for the soak time: no memory or handle trend, errors within budget'; From = 'WP-9.9' }
    'test-scale'       = @{ Does = 'Large-scale validation: the scale corpus on each search store, 10,000 workspaces, autoscaled ingestion (PRISM_RAG_SCALE_PROFILE)'; From = 'WP-10.4' }
    'test-ui'          = @{ Does = 'Browser journeys against the API host serving the built web client'; From = 'WP-1.12' }
    'test-eval'        = @{ Does = 'Evaluation run compared with the baseline (-Project layout: the layout page set)'; From = 'WP-4.11' }
    'test-parity'      = @{ Does = 'Parity suite against the fixtures of the fixed point (C0.3)'; From = 'C0.3' }
    'test-release'     = @{ Does = 'The upgrade test and the restore drill on Compose deployments of the built images'; From = 'WP-9.12' }
    'test-build'       = @{ Does = 'Tests of these build scripts'; From = 'WP-0.2' }
    'arch'             = @{ Does = 'Architecture tests and the framework probe'; From = 'WP-0.6' }
    'openapi-check'    = @{ Does = 'Diff the generated OpenAPI description against openapi/v1.json'; From = 'WP-0.2' }
    'api-check'        = @{ Does = 'Verify the public-API baselines'; From = 'WP-0.2' }
    'coverage'         = @{ Does = 'Merge all coverage reports into one Cobertura file and an HTML report'; From = 'WP-0.2' }
    'coverage-gate'    = @{ Does = 'Apply build/coverage-thresholds.json to the merged report'; From = 'WP-0.2' }
    'mutation'         = @{ Does = 'Mutation testing of the core projects'; From = 'WP-0.2' }
    'bench'            = @{ Does = 'Benchmarks compared with stored baselines'; From = 'WP-9.9' }
    'scan'             = @{ Does = 'Vulnerable-package, licence and secret scans'; From = 'WP-0.2' }
    'scan-history'     = @{ Does = 'Secret scan of the whole git history with Gitleaks in Docker (values redacted)'; From = 'WP-9.10' }
    'provenance'       = @{ Does = 'Text in common with the reference implementation, whose code is never copied; build/provenance.json lists what is accepted'; From = 'WP-9.10' }
    'deps-check'       = @{ Does = 'Fail when a project outside build/PreviewAdapters.txt resolves a pre-release package'; From = 'WP-0.1' }
    'notices'          = @{ Does = 'Regenerate THIRD-PARTY-NOTICES.md from the lock files (-Check verifies it)'; From = 'WP-0.1' }
    'status'           = @{ Does = 'Regenerate the summary of implementation/STATUS.md (-Check verifies it)'; From = 'WP-0.1' }
    'pack'             = @{ Does = 'Build the NuGet packages, the CLI tool and its self-contained binaries, and the npm package'; From = 'WP-0.7' }
    'python-client'    = @{ Does = 'Generate the Python client from openapi/v1.json and build its wheel (Docker, Python)'; From = 'WP-9.4' }
    'images'           = @{ Does = 'Build the container images of the Compose profiles into the local Docker'; From = 'WP-4.12' }
    'release-check'    = @{ Does = 'Traceability, the exit criteria of the releases and the documentation links'; From = 'WP-4.12' }
    'evidence-pack'    = @{ Does = 'Assemble the compliance evidence pack under artifacts/evidence-pack from the release commit (Docker)'; From = 'WP-10.7' }
    'release-notes'    = @{ Does = 'Write the release notes from the changes since the previous release tag'; From = 'WP-9.12' }
    'docs-build'       = @{ Does = 'Render the documentation site into artifacts/docs-site'; From = 'WP-9.12' }
    'layout-assets'    = @{ Does = 'Install the default layout model pack and the fonts of the layout page set in .layout/'; From = 'WP-5.2' }
    'deploy-assets'    = @{ Does = 'Generate Kubernetes assets and validate the Compose files'; From = 'WP-9.7' }
    'verify'           = @{ Does = 'format, web-lint, build, status, deps-check and the contract checks'; From = 'WP-0.1' }
    'ci-pr'            = @{ Does = 'Everything the pull-request pipeline runs'; From = 'WP-0.2' }
    'ci-nightly'       = @{ Does = 'The suites too slow for every change (-Project <suite>: one of them); not ci-pr'; From = 'WP-0.2' }
}

if ($Target -eq 'help') {
    Write-Host 'Usage: ./build.ps1 <target> [-Project <name>] [-Configuration Debug|Release] [-Check] [-Fix] [-Update]'
    Write-Host ''
    foreach ($name in $targets.Keys) {
        $available = Test-Path -LiteralPath (Join-Path $targetsDirectory "$name.ps1")
        $marker = if ($available) { ' ' } else { '-' }
        $note = if ($available) { '' } else { "  (arrives with $($targets[$name].From))" }
        Write-Host ("  {0} {1,-18} {2}{3}" -f $marker, $name, $targets[$name].Does, $note)
    }
    Write-Host ''
    Write-Host '  - marks a target that is not implemented yet.'
    exit 0
}

if (-not $targets.Contains($Target)) {
    Write-Host "Unknown target '$Target'. Run ./build.ps1 without arguments to list the targets."
    exit 2
}

$context = @{
    SolutionRoot  = $solutionRoot
    Solution      = Join-Path $solutionRoot 'PrismRag.slnx'
    ArtifactsRoot = Join-Path $solutionRoot 'artifacts'
    Targets       = $targets
    Project       = $Project
    Projects      = $Projects
    Configuration = $Configuration
    Check         = [bool]$Check
    Fix           = [bool]$Fix
    Update        = [bool]$Update
    Changed       = [bool]$Changed
    Smoke         = [bool]$Smoke
    Part          = $Part
}

. (Join-Path $targetsDirectory '_common.ps1')

Push-Location -LiteralPath $solutionRoot
try {
    Invoke-Target -Name $Target -Context $context
}
catch {
    Write-Host ''
    Write-Host "FAILED: $Target" -ForegroundColor Red
    Write-Host $_.Exception.Message
    exit 1
}
finally {
    Pop-Location
}

Write-Host ''
Write-Host "OK: $Target" -ForegroundColor Green
exit 0
