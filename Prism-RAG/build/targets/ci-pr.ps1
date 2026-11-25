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
    @{ Name = 'coverage' },
    @{ Name = 'coverage-gate' },
    @{ Name = 'test-e2e'; Context = (Copy-Context $Context @{ Smoke = $true }) },
    @{ Name = 'test-security' },
    @{ Name = 'pack' },
    @{ Name = 'scan' }
)
