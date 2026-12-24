# The chaos tier (Category=Chaos): hosts killed and restarted while runs go on. Too slow for every change; the nightly
# run and the pre-release checks run it.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Chaos'
