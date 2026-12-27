# The nightly run: the suites that are too slow for every change. It does not repeat ci-pr, which every push runs
# (D-R1-72), and it restores nothing: on a fresh clone, run restore first. The layout evaluation and the layout
# benchmarks need ./build.ps1 layout-assets; without its assets their tests are skipped.
#
#   ./build.ps1 ci-nightly                every suite, one after the other
#   ./build.ps1 ci-nightly -Project e2e   one suite: conformance, e2e, chaos, ui, eval, bench or mutation
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$suites = Get-NightlySuites $Context
$names = if ($Context.Project) { @($Context.Project) } else { @($suites.Keys) }
foreach ($name in $names) {
    if (-not $suites.Contains($name)) { throw "There is no nightly suite '$name'. The suites: $($suites.Keys -join ', ')." }
}

# The end-to-end suite runs every combination of the provider matrix (WP-9.6) at night; a change runs one of them.
$env:PRISM_RAG_E2E_MATRIX = '1'

Invoke-TargetSequence -Context $Context -Steps @($names | ForEach-Object { $suites[$_] })
