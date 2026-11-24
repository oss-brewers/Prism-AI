# The checks that guard the whole solution: formatting, lint, build, tracker, dependencies and contracts.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TargetSequence -Context $Context -Steps @(
    @{ Name = 'format'; Context = (Copy-Context $Context @{ Fix = $false }) },
    @{ Name = 'web-lint' },
    @{ Name = 'build' },
    @{ Name = 'status'; Context = (Copy-Context $Context @{ Check = $true }) },
    @{ Name = 'deps-check' },
    @{ Name = 'arch' },
    @{ Name = 'api-check' },
    @{ Name = 'openapi-check' },
    @{ Name = 'web-client-check' }
)
