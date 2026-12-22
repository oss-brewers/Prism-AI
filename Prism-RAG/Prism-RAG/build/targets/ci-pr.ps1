# Everything the pipeline runs for a change: restore exactly as locked, verify, every test tier, coverage and
# its gate, and the scans. Developers can run the same thing before they push.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TargetSequence -Context $Context -Steps @(
    @{ Name = 'restore'; Context = (Copy-Context $Context @{ Update = $false }) },
    @{ Name = 'verify' },
    @{ Name = 'test-build' },
    @{ Name = 'test-unit'; Context = (Copy-Context $Context @{ Project = $null }) },
    @{ Name = 'test-component' },
    @{ Name = 'test-conformance'; Context = (Copy-Context $Context @{ Changed = $true }) },
    @{ Name = 'test-integration' },
    @{ Name = 'test-e2e'; Context = (Copy-Context $Context @{ Smoke = $true }) },
    @{ Name = 'test-security' },
    # Coverage after every tier that measures it: some code, such as the resource grants and the upload scanning, has its
    # tests in the security tier only, and a gate run before that tier failed on it (2026-12-13).
    @{ Name = 'coverage' },
    @{ Name = 'coverage-gate' },
    @{ Name = 'pack' },
    @{ Name = 'scan' }
)
