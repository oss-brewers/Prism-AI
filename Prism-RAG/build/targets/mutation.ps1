# Mutation testing with Stryker.NET on the core projects: it changes the code in small ways and checks that a
# test notices. A project fails when fewer than 70 % of the mutants are caught.
#
# -Project <name> runs one project (the source project's name, for example PrismRag.SharedKernel).
# -Changed limits the mutants to files changed since the base commit.
#
# build/stryker-config.json gives each test run a minute beyond the time it took without a mutant. Stryker's own five
# seconds are not enough for tests that start a host or a database: it stopped them, and counts a run it stopped as a
# mutant caught, so a project passed on tests that had caught nothing (D-R1-74).
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Coverage.psm1') -Force

$breakAt = 70
$thresholds = Read-CoverageThresholds -Path (Join-Path $Context.SolutionRoot 'build/coverage-thresholds.json')
$core = @($thresholds['groups']['core']['assemblies'])

$selected = @(@($Context.Projects) + @($Context.Project) | Where-Object { $_ })
$names = if ($selected.Count -gt 0) { $selected } else { $core }

# A core project is mutated once it exists and has a test project beside it.
$targets = foreach ($name in $names) {
    $source = Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'src') -Recurse -Filter "$name.csproj" | Select-Object -First 1
    $tests = Join-Path $Context.SolutionRoot "tests/$name.Tests/$name.Tests.csproj"
    if ($source -and (Test-Path -LiteralPath $tests)) { [pscustomobject]@{ Name = $name; Source = $source.FullName; Tests = $tests } }
}
$targets = @($targets)

if ($targets.Count -eq 0) {
    Write-Host 'No core project with a test project exists yet, so there is nothing to mutate.'
    exit 0
}

foreach ($target in $targets) {
    Write-Step "Mutation testing $($target.Name) (break below $breakAt %)"

    $output = Join-Path $Context.ArtifactsRoot "mutation/$($target.Name)"
    $arguments = @(
        '--config-file', (Join-Path $Context.SolutionRoot 'build/stryker-config.json'),
        '--project', (Split-Path -Leaf $target.Source),
        '--test-project', $target.Tests,
        # The test projects run on Microsoft.Testing.Platform and have no VSTest host.
        '--test-runner', 'mtp',
        '--break-at', $breakAt,
        '--threshold-high', 90,
        '--threshold-low', 80,
        '--reporter', 'html', '--reporter', 'json', '--reporter', 'progress',
        '--output', $output
    )
    if ($Context.Changed) {
        $base = if ($env:COVERAGE_BASE) { $env:COVERAGE_BASE } else { 'origin/master' }
        $arguments += @('--since', $base)
    }

    Push-Location -LiteralPath (Split-Path -Parent $target.Tests)
    try { Invoke-Tool dotnet tool run dotnet-stryker -- @arguments }
    finally { Pop-Location }
}

Write-Host "Mutation testing passed for $($targets.Count) project(s). Reports are under artifacts/mutation."
exit 0
