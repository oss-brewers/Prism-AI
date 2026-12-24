# End-to-end journeys through the public API on the Aspire test host. -Smoke runs the subset marked Smoke=true.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'E2E' -Smoke:([bool]$Context.Smoke)
