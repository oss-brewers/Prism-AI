# The evaluation suite (WP-4.11, design 10 section 7): ingests the fixture corpus into the API host with PostgreSQL in a
# container, scores retrieval and answers, writes artifacts/eval/<suite>.json and .html, and fails when a metric of the
# committed baseline tests/eval/baseline.json drops by more than 0.02 (NFR-QUAL-008).
#
#   ./build.ps1 test-eval                 the MVP suite, offline (hash embeddings, extractive answers, lexical judge)
#   ./build.ps1 test-eval -Project full   the full suite
#   ./build.ps1 test-eval -Update         makes the run's scores the suite's baseline, for a reviewed change
#   ./build.ps1 test-eval -Project layout the layout analyser (WP-5.2) and the layout-aware PDF parser (WP-5.3) on the
#                                         generated page set, with the assets that ./build.ps1 layout-assets installs; they
#                                         write artifacts/eval/layout.json and pdf-layout.json
#   ./build.ps1 test-eval -Project cjk    the Chinese and mixed-language suite (WP-5.14), on the PostgreSQL store with the CJK
#                                         analyser, run nightly
#   ./build.ps1 test-eval -Project qdrant the MVP suite on the Qdrant search store (WP-5.13), in a container, held to the
#                                         same baseline (EvaluationOnQdrantTests, run nightly)
#
# A recording in tests/eval/recordings is replayed when it exists, so that the pull-request job scores the models the
# scheduled Live job recorded (PRISM_RAG_EVAL_BASE_URL and the models, with --mode record) without reaching them.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

if ($Context.Project -eq 'layout') {
    # The layout analyser on the page set (WP-5.2), then the layout-aware PDF parser on it (WP-5.3).
    foreach ($name in 'PrismRag.Plugins.Parsing.Layout.Onnx.Tests', 'PrismRag.Plugins.Parsing.Pdf.Tests') {
        $layout = $Context.Clone()
        $layout.Project = $name
        Invoke-TestTier -Context $layout -Tier 'Eval'
    }
    return
}

if ($Context.Project -eq 'qdrant') {
    $qdrant = $Context.Clone()
    $qdrant.Project = 'PrismRag.Evaluation.Tests'
    Invoke-TestTier -Context $qdrant -Tier 'Eval'
    return
}

$project = Join-Path $Context.SolutionRoot 'tests/PrismRag.Evaluation/PrismRag.Evaluation.csproj'
$suiteName = if ($Context.Project) { $Context.Project } else { 'mvp' }
$suite = Join-Path $Context.SolutionRoot "tests/eval/suites/$suiteName.json"
if (-not (Test-Path -LiteralPath $suite)) { throw "There is no suite $suite." }

$recordings = Join-Path $Context.SolutionRoot 'tests/eval/recordings'
$mode = if ((Test-Path -LiteralPath (Join-Path $recordings 'answers.cassette.json')) -and (Test-Path -LiteralPath (Join-Path $recordings 'embeddings.bin'))) { 'replay' } else { 'offline' }

Write-Step 'Building the evaluation harness'
Invoke-Tool dotnet build $project --configuration $Context.Configuration

Write-Step "Evaluating the $suiteName suite ($mode)"
$arguments = @(
    'run', '--project', $project, '--no-build', '--configuration', $Context.Configuration, '--',
    'run', '--suite', $suite, '--mode', $mode, '--recordings', $recordings,
    '--baseline', (Join-Path $Context.SolutionRoot 'tests/eval/baseline.json'),
    '--reports', (Join-Path $Context.ArtifactsRoot 'eval')
)
if ($Context.Update) { $arguments += '--update-baseline' }

Push-Location $Context.SolutionRoot
try {
    # The host's own logging is left out; the harness's summary is what the run says.
    & dotnet @arguments 2>&1 | Where-Object { "$_" -notmatch '^\s+(Executed DbCommand|INSERT|SELECT|VALUES|RETURNING|FROM|WHERE|ORDER|LIMIT|UPDATE|SET|DELETE|\[testcontainers)' }
    $exit = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($exit -ne 0) { throw "The evaluation failed with exit code $exit." }
