# Integration tests: cross-module flows on real infrastructure in containers.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Integration'
