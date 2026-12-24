# Component tests: one module or host in process, with in-memory plugins.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Component'
