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

# The browser journeys run J1 and J3 in each browser of the matrix at night (BrowserMatrixTests, WP-9.11): the three
# engines Playwright installs, and the Chromium-based browsers the runner has. A previous major version joins when
# PRISM_RAG_BROWSER_PREVIOUS_<ENGINE> names its executable.
$env:PRISM_RAG_BROWSER_MATRIX = $env:PRISM_RAG_BROWSER_MATRIX ?? 'chromium,firefox,webkit,chrome,msedge'

Invoke-TargetSequence -Context $Context -Steps @($names | ForEach-Object { $suites[$_] })
