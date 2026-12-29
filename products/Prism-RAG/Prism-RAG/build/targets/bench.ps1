# The benchmarks (WP-9.9; design 10 section 9): every test of the Perf tier whose class name ends in Bench, across the
# solution, without coverage. Those of the load project (RetrievalLatencyBench, ChatOverheadBench,
# IngestionThroughputBench) write artifacts/perf/<profile>/bench-*.json; their measured gates are then compared with the
# runner's stored baseline, tests/perf/baselines/<runner>.json, and a figure more than 15 % worse fails the target. The
# runner is PRISM_RAG_BENCH_RUNNER, "local" when unset; a runner without a baseline is compared with nothing.
# The layout benchmarks of WP-5.2 and WP-5.3 run when ./build.ps1 layout-assets has installed their assets.
#
#   ./build.ps1 bench -Configuration Release
#   ./build.ps1 bench -Configuration Release -Update   makes this run's figures the runner's baseline, for a reviewed change
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$loadProfile = if ($env:PRISM_RAG_LOAD_PROFILE) { $env:PRISM_RAG_LOAD_PROFILE } else { 'smoke' }
$reports = Join-Path $Context.ArtifactsRoot "perf/$loadProfile"
Get-ChildItem -LiteralPath $reports -Filter 'bench-*.json' -ErrorAction SilentlyContinue | Remove-Item -Force

Invoke-TestTier -Context $Context -Tier 'Perf' -ExtraFilter @('--filter-class', '*Bench') -NoCoverage

# The figures of this run, by "<scenario>/<gate>", with whether lower is better.
$measured = [ordered]@{}
foreach ($file in Get-ChildItem -LiteralPath $reports -Filter 'bench-*.json' -ErrorAction SilentlyContinue) {
    $report = Get-Content -Raw -LiteralPath $file.FullName | ConvertFrom-Json
    foreach ($gate in $report.gates) {
        if ($null -ne $gate.measured) {
            $measured["$($report.scenario)/$($gate.name)"] = [pscustomobject]@{ Value = [double]$gate.measured; Lower = $gate.target.StartsWith([string][char]0x2264) }
        }
    }
}

$runner = if ($env:PRISM_RAG_BENCH_RUNNER) { $env:PRISM_RAG_BENCH_RUNNER } else { 'local' }
$baselinePath = Join-Path $Context.SolutionRoot "tests/perf/baselines/$runner.json"
if ($Context.Update) {
    $baseline = [ordered]@{}
    foreach ($key in $measured.Keys) { $baseline[$key] = $measured[$key].Value }
    New-Item -ItemType Directory -Force -Path (Split-Path $baselinePath) | Out-Null
    $baseline | ConvertTo-Json | Set-Content -LiteralPath $baselinePath -Encoding utf8NoBOM
    Write-Step "Wrote the baseline of runner '$runner': $baselinePath"
    return
}

if (-not (Test-Path -LiteralPath $baselinePath)) {
    Write-Step "No baseline for runner '$runner' ($baselinePath); the figures are not compared."
    return
}

Write-Step "Comparing with the baseline of runner '$runner'"
$baseline = Get-Content -Raw -LiteralPath $baselinePath | ConvertFrom-Json -AsHashtable
$regressions = @()
foreach ($key in $measured.Keys) {
    if (-not $baseline.ContainsKey($key) -or [double]$baseline[$key] -le 0) { continue }
    $before = [double]$baseline[$key]
    $now = $measured[$key].Value
    $change = if ($measured[$key].Lower) { ($now - $before) / $before } else { ($before - $now) / $before }
    $line = '{0,-60} {1,12:0.###} -> {2,12:0.###}  {3,7:+0.0;-0.0} %' -f $key, $before, $now, ($change * 100)
    Write-Host "  $line"
    if ($change -gt 0.15) { $regressions += $line }
}

if ($regressions.Count -gt 0) {
    throw "Benchmarks more than 15 % worse than the baseline:`n$($regressions -join "`n")"
}
