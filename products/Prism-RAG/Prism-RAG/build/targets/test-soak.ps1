# The soak (Category=Soak, WP-9.9): a mixed workload for the profile's soak time (5 minutes smoke, 1 hour weekly, 72
# hours release; PRISM_RAG_LOAD_SOAK sets another, such as 02:00:00), with the hosts' memory and handles sampled and held
# to no upward trend, and failed requests to the error budget. Same profiles and variables as test-load.
#
#   ./build.ps1 test-soak -Configuration Release
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$loadProfile = if ($env:PRISM_RAG_LOAD_PROFILE) { $env:PRISM_RAG_LOAD_PROFILE } else { 'smoke' }
Write-Step "Soak, profile $loadProfile"
Invoke-TestTier -Context $Context -Tier 'Soak' -NoCoverage
