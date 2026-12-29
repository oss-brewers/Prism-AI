# The parity suite (C0.3): runs tests/PrismRag.Parity.Tests, which replays the paths of the platform recorded at the
# fixed point and compares what they give with the fixtures in tests/fixtures/parity. TRX output goes under
# artifacts/test/parity.
#
#   ./build.ps1 test-parity           compares with the fixtures
#   ./build.ps1 test-parity -Update   records the fixtures again (PRISM_RAG_PARITY_RECORD=1), for a reviewed change
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$project = Resolve-TestProject $Context 'PrismRag.Parity.Tests'
$results = Join-Path $Context.ArtifactsRoot 'test/parity'
Clear-TestResults $results
$arguments = @(
    '--configuration', $Context.Configuration,
    '--results-directory', $results,
    '--report-trx'
)

$previous = $env:PRISM_RAG_PARITY_RECORD
try {
    if ($Context.Update) {
        Write-Step 'Recording the parity fixtures'
        $env:PRISM_RAG_PARITY_RECORD = '1'
    }
    else {
        Write-Step 'Running the parity suite against the fixtures of the fixed point'
        $env:PRISM_RAG_PARITY_RECORD = $null
    }

    Invoke-Tool dotnet test --project $project @arguments
}
finally {
    $env:PRISM_RAG_PARITY_RECORD = $previous
}
