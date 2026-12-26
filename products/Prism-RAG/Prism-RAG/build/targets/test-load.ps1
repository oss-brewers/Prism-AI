# The load scenarios and benchmarks (Category=Perf, WP-9.9; design 10 sections 2 and 9), without coverage. Each scenario
# gates its NFR targets and writes artifacts/perf/<profile>/<scenario>.json, with a line a gate in summary.md.
#
#   PRISM_RAG_LOAD_PROFILE   smoke (the default: one machine, minutes), weekly or release (the reference corpus, a
#                           thousand streams, API x8 and workers x16)
#   PRISM_RAG_LOAD_TARGET    the API of a deployment to drive (the scale profile); unset, the scenarios start the API host
#                           in their own process with PostgreSQL in a container. docs/operate/performance.md lists the
#                           other variables a deployment needs.
#
#   ./build.ps1 test-load -Configuration Release
#   ./build.ps1 test-load -Configuration Release -Project PrismRag.LoadTests
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$loadProfile = if ($env:PRISM_RAG_LOAD_PROFILE) { $env:PRISM_RAG_LOAD_PROFILE } else { 'smoke' }
Write-Step "Load profile: $loadProfile"

# A run's reports replace the last run's of the same profile.
$reports = Join-Path $Context.ArtifactsRoot "perf/$loadProfile"
if (Test-Path -LiteralPath $reports) { Remove-Item -LiteralPath $reports -Recurse -Force }

Invoke-TestTier -Context $Context -Tier 'Perf' -NoCoverage
