# Helpers shared by the target scripts. Dot-sourced by build.ps1 and by each target.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

<#
    Runs a native command and throws when it exits with a non-zero code, so that a failing step stops the target.
    Usage: Invoke-Tool dotnet build PrismRag.slnx --no-restore
#>
function Invoke-Tool {
    $command = $args[0]
    $arguments = @($args | Select-Object -Skip 1)
    Write-Host "> $command $($arguments -join ' ')" -ForegroundColor DarkGray

    # Resolve to the executable, never to a PowerShell wrapper script. On Windows "npm" would otherwise
    # resolve to npm.ps1, which re-reads the calling line and so breaks when arguments are passed as an array.
    $executable = Get-Command -Name $command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $executable) { throw "'$command' was not found on the PATH." }

    & $executable.Source @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "'$command $($arguments -join ' ')' exited with code $LASTEXITCODE."
    }
}

<#
    Runs a command that depends on the network, such as an image build that downloads its base, and tries it again when it
    fails: three times in all, with a pause between. The last failure is the target's (D-R1-97).
#>
function Invoke-ToolPatiently([Parameter(Mandatory)][object[]]$Command, [int]$Attempts = 3, [int]$PauseSeconds = 20) {
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Tool @Command
            return
        }
        catch {
            if ($attempt -ge $Attempts) { throw }
            Write-Host "Attempt $attempt of $Attempts failed: $($_.Exception.Message) Trying again in $PauseSeconds s."
            Start-Sleep -Seconds $PauseSeconds
        }
    }
}

<#
    Runs another target. A target that is in the plan but has no script yet fails with the work package that delivers it.
#>
function Invoke-Target {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][hashtable]$Context
    )

    $script = Join-Path $PSScriptRoot "$Name.ps1"
    if (-not (Test-Path -LiteralPath $script)) {
        $from = if ($Context.Targets.Contains($Name)) { $Context.Targets[$Name].From } else { 'a later work package' }
        throw "The target '$Name' is not implemented yet. It arrives with $from."
    }

    $global:LASTEXITCODE = 0
    & $script -Context $Context
    if ($LASTEXITCODE -ne 0) {
        throw "The target '$Name' failed with exit code $LASTEXITCODE."
    }
}

function Test-TargetAvailable([string]$Name) {
    return Test-Path -LiteralPath (Join-Path $PSScriptRoot "$Name.ps1")
}

<# Returns a copy of the context with some values replaced, for a target that calls another with different switches. #>
function Copy-Context([hashtable]$Context, [hashtable]$Overrides) {
    $copy = $Context.Clone()
    foreach ($key in $Overrides.Keys) { $copy[$key] = $Overrides[$key] }
    return $copy
}

<#
    Runs a list of targets in order. Each step is @{ Name = '...'; Context = <context> }. A step whose target
    does not exist yet is not run; it is listed at the end with the work package that delivers it, so that a
    composite target grows stricter as the plan is executed and never passes by accident.
#>
function Invoke-TargetSequence {
    param([Parameter(Mandatory)][hashtable]$Context, [Parameter(Mandatory)][hashtable[]]$Steps)

    $skipped = @()
    foreach ($step in $Steps) {
        $stepContext = if ($step.ContainsKey('Context')) { $step.Context } else { $Context }
        if (Test-TargetAvailable $step.Name) {
            Invoke-Target -Name $step.Name -Context $stepContext
        }
        else {
            $skipped += "$($step.Name) (arrives with $($Context.Targets[$step.Name].From))"
        }
    }

    if ($skipped.Count -gt 0) {
        Write-Step 'Steps not run because their targets do not exist yet'
        foreach ($item in $skipped) { Write-Host "  - $item" -ForegroundColor Yellow }
    }
}

<#
    The argument that limits how many test projects run together, from PRISM_RAG_TEST_MODULES: for a machine whose
    container engine cannot start every project's containers at once (Docker Desktop on Windows), and for the pipeline,
    whose runner cannot start every test host at once (it sets 4). Unset, all run at once. Every tier uses it, the unit
    tests included (D-R1-62).
#>
function Get-TestModuleArguments {
    if ($env:PRISM_RAG_TEST_MODULES) {
        return @('--max-parallel-test-modules', $env:PRISM_RAG_TEST_MODULES)
    }
    return @()
}

<#
    The arguments that measure coverage, the same in every tier: a Cobertura report, with the collector's settings from
    build/coverage-settings.xml, which keep it from rewriting assemblies before the test host starts (D-R1-65).
#>
function Get-CoverageArguments([hashtable]$Context) {
    return @('--coverage', '--coverage-output-format', 'cobertura', '--coverage-settings', (Join-Path $Context.SolutionRoot 'build/coverage-settings.xml'))
}

<#
    Finds the test projects whose test-host controller crashed, in the output of a dotnet test run (D-R1-65). The
    controller is the test platform's own process that starts the test host; no test code runs in it. On the
    pipeline's runner a test host sometimes never completes its connection back to the controller: the platform's
    report extension then gives up waiting with a TimeoutException, or fails when it disposes of the pipe it waited
    on, nothing handles either, and the controller aborts with exit code 134. Most such projects ran no test; some
    ran theirs. The stack names the controller's host, or only the report extension when the failure surfaced while
    it was disposed of (the run of 2026-12-14). Returns the paths of those test assemblies. A project that failed in
    any other way is not returned, and the caller fails the run when any test failed.
#>
function Get-TestHostCrashes([string[]]$Lines) {
    $crashes = [System.Collections.Generic.List[string]]::new()
    $assembly = $null
    $block = [System.Text.StringBuilder]::new()

    $close = {
        if ($assembly -and $block.ToString() -match 'Exit code: 134' -and
            $block.ToString() -match 'Unhandled exception\.' -and
            $block.ToString() -match 'at Microsoft\.Testing\.(Platform\.Hosts\.TestHostControllersTestHost|Extensions\.TrxReport\.Abstractions\.TrxProcessLifetimeHandler)\.') {
            $crashes.Add($assembly)
        }
    }

    foreach ($raw in $Lines) {
        $line = $raw -replace '\x1b?\[[0-9;]*m', ''
        if ($line -match '^\s*(?<dll>\S+\.dll) \([^)]*\) (?<outcome>passed|failed|Zero tests ran|skipped)') {
            & $close
            $assembly = if ($Matches.outcome -in 'failed', 'Zero tests ran') { $Matches.dll } else { $null }
            [void]$block.Clear()
        }
        elseif ($line -match '^\s*(Running tests from |Test run summary:)') {
            & $close
            $assembly = $null
            [void]$block.Clear()
        }
        elseif ($assembly) {
            [void]$block.AppendLine($line)
        }
    }
    & $close

    return @($crashes | Select-Object -Unique)
}

<# Reads the failed-test and errored-project counts from the summary that closes a dotnet test run. #>
function Get-TestRunCounts([string[]]$Lines) {
    $counts = @{ Failed = 0; Errors = 0 }
    foreach ($raw in $Lines) {
        $line = $raw -replace '\x1b?\[[0-9;]*m', ''
        if ($line -match '^\s*failed:\s*(\d+)') { $counts.Failed = [int]$Matches[1] }
        elseif ($line -match '^\s*error:\s*(\d+)') { $counts.Errors = [int]$Matches[1] }
    }
    return $counts
}

<#
    Runs dotnet test over the whole solution. When the run fails only because test-host controllers crashed
    (Get-TestHostCrashes), it runs each of those projects again on its own, and passes if they all pass. A failed
    test, or a project that failed in any other way, fails the run as before (D-R1-65).
#>
function Invoke-SolutionTests {
    param([Parameter(Mandatory)][hashtable]$Context, [Parameter(Mandatory)][string[]]$Arguments)

    $executable = Get-Command -Name dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $executable) { throw "'dotnet' was not found on the PATH." }

    $testArguments = @('test', '--solution', $Context.Solution) + $Arguments
    Write-Host "> dotnet $($testArguments -join ' ')" -ForegroundColor DarkGray
    $lines = [System.Collections.Generic.List[string]]::new()
    & $executable.Source @testArguments 2>&1 | ForEach-Object {
        $line = "$_"
        $lines.Add($line)
        Write-Host $line
    }
    $exitCode = $LASTEXITCODE
    if ($exitCode -eq 0) { return }

    $failure = "'dotnet $($testArguments -join ' ')' exited with code $exitCode."
    $crashes = @(Get-TestHostCrashes $lines)
    $counts = Get-TestRunCounts $lines
    if ($crashes.Count -eq 0 -or $counts.Failed -ne 0 -or $counts.Errors -ne $crashes.Count) { throw $failure }

    Write-Warning ("$($crashes.Count) test project(s) lost to a crash of the test platform's controller process, " +
        'with no failed test (D-R1-65). Running each of them again on its own.')
    foreach ($assembly in $crashes) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($assembly)
        Write-Step "Running $name again"
        Invoke-Tool dotnet test --project (Resolve-TestProject $Context $name) @Arguments
    }
}

<#
    The filter of a tier, or of its subset marked Smoke=true. The runner takes a second --filter-trait as an
    alternative, so two traits that must both hold go into one query (D-R1-70).
#>
function Get-TierFilterArguments([string]$Tier, [switch]$Smoke) {
    if ($Smoke) { return @('--filter-query', "/[(Category=$Tier)&(Smoke=true)]") }
    return @('--filter-trait', "Category=$Tier")
}

<#
    Runs the tests of one tier (Component, Conformance, Integration, E2E, Security) with coverage and TRX output
    under artifacts/test/<tier>. A tier without any test yet is reported and passes.
#>
function Invoke-TestTier {
    param([Parameter(Mandatory)][hashtable]$Context, [Parameter(Mandatory)][string]$Tier, [string[]]$ExtraFilter = @(), [switch]$Smoke, [switch]$NoCoverage)

    $folder = $Tier.ToLowerInvariant()
    $results = Join-Path $Context.ArtifactsRoot "test/$folder"

    # A tier that measures time (Perf, Soak) runs without coverage, whose instrumentation would slow what it measures.
    $coverage = if ($NoCoverage) { @() } else { @(Get-CoverageArguments $Context) }
    $arguments = @(
        '--configuration', $Context.Configuration
    ) + @(Get-TierFilterArguments $Tier -Smoke:$Smoke) + $ExtraFilter + $coverage + @(
        '--results-directory', $results,
        '--report-trx',
        # Exit code 8 means that no test matched the filter. A tier that has no tests yet is not a failure.
        '--ignore-exit-code', '8'
    )

    $arguments += @(Get-TestModuleArguments)

    Write-Step "Running the $Tier tests"
    if ($Context.Project) {
        Invoke-Tool dotnet test --project (Resolve-TestProject $Context $Context.Project) @arguments
    }
    else {
        Clear-TestResults $results
        Invoke-SolutionTests -Context $Context -Arguments $arguments
    }
}

<#
    The suites of the nightly run, by name, each a list of steps for Invoke-TargetSequence: what is too slow for every
    change. ci-pr is not among them, because every push runs it (D-R1-72). The pipeline gives each suite a job of its own
    (.github/workflows/nightly.yml), and mutation a job for each core project; tests/build/nightly.Tests.ps1 holds the
    workflow to this list.
#>
function Get-NightlySuites([Parameter(Mandatory)][hashtable]$Context) {
    # The project of the call names the suite; it is not a project of the targets.
    $all = Copy-Context $Context @{ Project = $null; Changed = $false; Smoke = $false }
    return [ordered]@{
        conformance = @(@{ Name = 'test-conformance'; Context = $all })
        e2e         = @(@{ Name = 'test-e2e'; Context = $all })
        chaos       = @(@{ Name = 'test-chaos'; Context = $all })
        ui          = @(@{ Name = 'test-ui'; Context = $all })
        eval        = @(
            @{ Name = 'test-eval'; Context = $all },
            @{ Name = 'test-eval'; Context = (Copy-Context $all @{ Project = 'qdrant' }) },
            @{ Name = 'test-eval'; Context = (Copy-Context $all @{ Project = 'cjk' }) },
            @{ Name = 'test-eval'; Context = (Copy-Context $all @{ Project = 'layout' }) })
        bench       = @(@{ Name = 'bench'; Context = $all })
        mutation    = @(@{ Name = 'mutation'; Context = $all })
    }
}

<#
    Removes the reports of earlier runs of a tier. A run of the whole tier replaces them all; without this, the
    coverage of code that has since changed would be merged into the new figures. A run of one project keeps
    them, so that the reports of the other projects stay.
#>
function Clear-TestResults([string]$Directory) {
    if (-not (Test-Path -LiteralPath $Directory)) { return }

    # The test platform also writes a copy of each report into a folder of its own per run
    # (<user>_<machine>_<time>/In/<machine>/). The coverage target gathers reports at any depth, so a copy left
    # from an earlier build would be merged with the new figures, against line numbers that no longer match.
    Get-ChildItem -LiteralPath $Directory -Recurse -File |
        Where-Object { $_.Name -like '*.cobertura.xml' -or $_.Extension -eq '.trx' } |
        Remove-Item -Force
    Get-ChildItem -LiteralPath $Directory -Recurse -Directory |
        Sort-Object { $_.FullName.Length } -Descending |
        Where-Object { -not (Get-ChildItem -LiteralPath $_.FullName -Force) } |
        Remove-Item -Force
}

<# Finds a test project file by project name. #>
function Resolve-TestProject([hashtable]$Context, [string]$Name) {
    $path = Join-Path $Context.SolutionRoot "tests/$Name/$Name.csproj"
    if (-not (Test-Path -LiteralPath $path)) { throw "There is no test project '$Name' under tests/." }
    return $path
}
