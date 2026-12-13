# Unit tests with coverage and TRX output under artifacts/test/unit, then the web tests.
# -Project <name> runs one test project and skips the web tests.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$results = Join-Path $Context.ArtifactsRoot 'test/unit'
$common = @(
    '--configuration', $Context.Configuration,
    '--filter-trait', 'Category=Unit',
    '--coverage', '--coverage-output-format', 'cobertura',
    '--results-directory', $results,
    '--report-trx',
    # Exit code 8 means that no test matched the filter. A test project that holds another tier only, such as
    # the conformance tests, has no unit tests, and that is not a failure.
    '--ignore-exit-code', '8'
) + @(Get-TestModuleArguments)

if ($Context.Project) {
    Write-Step "Running the unit tests of $($Context.Project)"
    $project = Resolve-TestProject $Context $Context.Project
    Invoke-Tool dotnet test --project $project @common
}
else {
    Write-Step 'Running the unit tests'
    Clear-TestResults $results
    Invoke-Tool dotnet test --solution $Context.Solution @common

    Invoke-Target -Name 'web-test' -Context $Context
}
