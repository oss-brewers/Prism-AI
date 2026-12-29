# The large-scale validation (Category=Scale, WP-10.4; NFR-SCALE-003 and 005): ScaleSearchScenario writes the scale corpus
# to each search store and searches it, ScaleTenancyScenario puts 10,000 workspaces on each store and on the platform, and
# ScaleIngestionScenario ingests at a sustained rate with autoscaled workers. Without coverage. Each scenario writes
# artifacts/perf/scale-<profile>/<scenario>.json, with a line a gate in summary.md.
#
#   PRISM_RAG_SCALE_PROFILE   smoke (the default: minutes on one machine), local (a workstation: 500,000 chunks a store,
#                            10,000 workspaces) or full (the plan's scale on a dedicated environment: 100 million chunks)
#   PRISM_RAG_SCALE_STORES    the stores to drive, comma-separated: postgres, qdrant, elasticsearch, opensearch
#
# docs/operate/scale-validation.md lists the other variables, the resources each profile needs and the dedicated
# environment's settings.
#
#   ./build.ps1 test-scale -Configuration Release
#   ./build.ps1 test-scale -Configuration Release -Project PrismRag.LoadTests
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$scaleProfile = if ($env:PRISM_RAG_SCALE_PROFILE) { $env:PRISM_RAG_SCALE_PROFILE } else { 'smoke' }
Write-Step "Scale profile: $scaleProfile"

# A run's reports replace the last run's of the same profile.
$reports = Join-Path $Context.ArtifactsRoot "perf/scale-$scaleProfile"
if (Test-Path -LiteralPath $reports) { Remove-Item -LiteralPath $reports -Recurse -Force }

Invoke-TestTier -Context $Context -Tier 'Scale' -NoCoverage
