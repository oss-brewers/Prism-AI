# The nightly run: everything in ci-pr, then the suites that are too slow for every change.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-Target -Name 'ci-pr' -Context $Context

# The end-to-end suite runs every combination of the provider matrix (WP-9.6) at night; a change runs one of them.
$env:PRISMRAG_E2E_MATRIX = '1'

# The browser journeys run J1 and J3 in each browser of the matrix at night (BrowserMatrixTests, WP-9.11): the three
# engines Playwright installs, and the Chromium-based browsers the runner has. A previous major version joins when
# PRISMRAG_BROWSER_PREVIOUS_<ENGINE> names its executable.
$env:PRISMRAG_BROWSER_MATRIX = $env:PRISMRAG_BROWSER_MATRIX ?? 'chromium,firefox,webkit,chrome,msedge'

Invoke-TargetSequence -Context $Context -Steps @(
    @{ Name = 'test-conformance'; Context = (Copy-Context $Context @{ Changed = $false }) },
    @{ Name = 'test-e2e'; Context = (Copy-Context $Context @{ Smoke = $false }) },
    @{ Name = 'test-chaos' },
    @{ Name = 'test-ui' },
    @{ Name = 'test-eval' },
    @{ Name = 'test-eval'; Context = (Copy-Context $Context @{ Project = 'qdrant' }) },
    @{ Name = 'test-eval'; Context = (Copy-Context $Context @{ Project = 'cjk' }) },
    @{ Name = 'bench' },
    @{ Name = 'mutation'; Context = (Copy-Context $Context @{ Changed = $false }) }
)
