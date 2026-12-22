# Conformance kits: every implementation of a port against the same suite. -Changed is accepted for the pipeline; until plugins exist every kit runs.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Conformance'
