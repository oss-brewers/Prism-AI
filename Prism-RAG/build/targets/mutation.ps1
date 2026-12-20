# Mutation testing with Stryker.NET on the core projects: it changes the code in small ways and checks that a
# test notices. A project fails when fewer than 70 % of the mutants are caught.
#
# -Project <name> runs one project (the source project's name, for example PrismRag.SharedKernel).
# -Changed limits the mutants to files changed since the base commit.
# -Part 2-of-4 tests the second of four parts of each project and judges nothing: a whole project can take longer than
#  the six hours of a hosted runner. Once the reports of every part are under artifacts/mutation, -Check adds them up.
# -Check tests nothing: it applies the gate to the reports that are there, and prints every score.
#
# build/stryker-config.json gives each test run a minute beyond the time it took without a mutant. Stryker's own five
# seconds are not enough for tests that start a host or a database: it stopped them, and counts a run it stopped as a
# mutant caught, so a project passed on tests that had caught nothing (D-R1-74).
#
# Mutants that only change the argument of ConfigureAwait are left out of the score, since no test can notice them; so
# Stryker's own score, in its report, is lower. A project also fails when they count as caught: its tests then failed
# for another reason (D-R1-83; build/lib/Mutation.psm1).
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Coverage.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '../lib/Mutation.psm1') -Force

$breakAt = 70
$thresholds = Read-CoverageThresholds -Path (Join-Path $Context.SolutionRoot 'build/coverage-thresholds.json')
$core = @($thresholds['groups']['core']['assemblies'])
$root = Join-Path $Context.ArtifactsRoot 'mutation'
$part = if ($Context.Part) { ConvertTo-MutationPart $Context.Part } else { $null }

# The tests of a project are those of the test project beside it. The canvas's building blocks of PrismRag.AI (the body of
# a container, an agent's run, citations) are tested where the nodes built on them are, so those tests count as well.
$alsoTestedBy = @{ 'PrismRag.AI' = @('PrismRag.Plugins.Nodes.Tests') }

$selected = @(@($Context.Projects) + @($Context.Project) | Where-Object { $_ })
$names = if ($selected.Count -gt 0) { $selected } else { $core }

# The reports of a project: its only one, or one for each part. Throws when a part is missing.
function Get-Reports([string]$Name) {
    $folder = Join-Path $root $Name
    $whole = Join-Path $folder 'reports/mutation-report.json'
    if (Test-Path -LiteralPath $whole) { return , @($whole) }

    $parts = @(Get-ChildItem -LiteralPath $folder -Directory -ErrorAction Ignore | Where-Object Name -Match '^\d+-of-\d+$')
    if ($parts.Count -eq 0) { throw 'there is no report' }
    $of = (ConvertTo-MutationPart $parts[0].Name).Of
    return , @(1..$of | ForEach-Object {
            $report = Join-Path $folder "$_-of-$of/reports/mutation-report.json"
            if (-not (Test-Path -LiteralPath $report)) { throw "part $_ of $of has no report" }
            $report
        })
}

# Prints the score of each project and fails when one of them does not pass.
function Assert-Mutation([string[]]$Projects) {
    $rows = foreach ($name in $Projects) {
        try {
            $measured = Measure-Mutation @(Get-Reports $name | ForEach-Object { $_ } | ForEach-Object { Read-MutationReport $_ })
            [pscustomobject]@{ Project = $name; Score = ('{0:0.00} %' -f $measured.Score); Caught = $measured.Killed; TimedOut = $measured.Timeout; Missed = $measured.Survived; NotCovered = $measured.NoCoverage; Problem = Get-MutationProblem $measured $breakAt }
        }
        catch { [pscustomobject]@{ Project = $name; Score = '-'; Caught = $null; TimedOut = $null; Missed = $null; NotCovered = $null; Problem = $_.Exception.Message } }
    }
    $rows | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Host
    if ($env:GITHUB_STEP_SUMMARY) {
        $table = @('| Project | Score | Caught | Timed out | Missed | Not covered | Problem |', '|---|---|---|---|---|---|---|') +
        @($rows | ForEach-Object { "| $($_.Project) | $($_.Score) | $($_.Caught) | $($_.TimedOut) | $($_.Missed) | $($_.NotCovered) | $($_.Problem) |" })
        [System.IO.File]::AppendAllLines($env:GITHUB_STEP_SUMMARY, [string[]]$table)
    }

    $failed = @($rows | Where-Object Problem)
    if ($failed.Count -gt 0) { throw "Mutation testing failed for $($failed.Count) of $(@($rows).Count) project(s): $(($failed | ForEach-Object { "$($_.Project) ($($_.Problem))" }) -join '; ')" }
}

if ($Context.Check) {
    Assert-Mutation $names
    exit 0
}

# A core project is mutated once it exists and has a test project beside it.
$targets = foreach ($name in $names) {
    $source = Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'src') -Recurse -Filter "$name.csproj" | Select-Object -First 1
    $tests = Join-Path $Context.SolutionRoot "tests/$name.Tests/$name.Tests.csproj"
    if ($source -and (Test-Path -LiteralPath $tests)) { [pscustomobject]@{ Name = $name; Source = $source.FullName; Tests = @($tests) + @($alsoTestedBy[$name] | Where-Object { $_ } | ForEach-Object { Resolve-TestProject $Context $_ }) } }
}
$targets = @($targets)

if ($targets.Count -eq 0) {
    Write-Host 'No core project with a test project exists yet, so there is nothing to mutate.'
    exit 0
}

# A mutant can turn a loop into one that fills the memory until its time is up. With the heap of each process limited it
# ends with an exception, which a test notices, and not with the machine (D-R1-85). The value is hexadecimal: 4 GiB.
$env:DOTNET_GCHeapHardLimit = $env:DOTNET_GCHeapHardLimit ?? '0x100000000'

# Nor do the tests' hosts watch their configuration files. A mutant that breaks the start of a host can leave its
# watchers behind, one for each host, and Linux allows a user 128: once they are used up no host starts any more, and
# every later mutant counts as caught (D-R1-83).
$env:DOTNET_hostBuilder__reloadConfigOnChange = 'false'

foreach ($target in $targets) {
    $label = if ($part) { ", part $($part.Number) of $($part.Of)" } else { '' }
    Write-Step "Mutation testing $($target.Name)$label"

    # Reports of an earlier run would be added to this one's.
    $folder = Join-Path $root $target.Name
    $output = if ($part) { Join-Path $folder $Context.Part } else { $folder }
    foreach ($old in @($output, (Join-Path $folder 'reports'))) {
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force }
    }

    $arguments = @(
        '--config-file', (Join-Path $Context.SolutionRoot 'build/stryker-config.json'),
        '--project', (Split-Path -Leaf $target.Source)
        @($target.Tests | ForEach-Object { '--test-project', $_ })
        # The test projects run on Microsoft.Testing.Platform and have no VSTest host.
        '--test-runner', 'mtp',
        # The gate is applied below, to all the parts of a project at once.
        '--break-at', 0,
        '--threshold-high', 90,
        '--threshold-low', 80,
        '--reporter', 'html', '--reporter', 'json', '--reporter', 'progress',
        # What the hosts and containers of the tests printed, under logs/test-servers: the reports do not say why a test failed.
        '--log-to-file',
        '--output', $output
    )
    if ($Context.Changed) {
        $base = if ($env:COVERAGE_BASE) { $env:COVERAGE_BASE } else { 'origin/master' }
        $arguments += @('--since', $base)
    }
    if ($part) {
        $sourceFolder = Split-Path -Parent $target.Source
        $files = @(Get-ChildItem -LiteralPath $sourceFolder -Recurse -File -Filter *.cs | ForEach-Object {
                [pscustomobject]@{ Path = [System.IO.Path]::GetRelativePath($sourceFolder, $_.FullName).Replace('\', '/'); Length = $_.Length }
            } | Where-Object Path -NotMatch '^(bin|obj)/')
        foreach ($file in (Select-MutationPart -Files $files -Number $part.Number -Of $part.Of)) { $arguments += @('--mutate', $file) }
    }

    Push-Location -LiteralPath (Split-Path -Parent $target.Tests[0])
    try { Invoke-Tool dotnet tool run dotnet-stryker -- @arguments }
    finally { Pop-Location }
}

if ($part) {
    Write-Host "Tested part $($part.Number) of $($part.Of). ./build.ps1 mutation -Check judges the project once every part has run."
    exit 0
}

Assert-Mutation @($targets.Name)
Write-Host "Mutation testing passed for $($targets.Count) project(s). Reports are under artifacts/mutation."
exit 0
