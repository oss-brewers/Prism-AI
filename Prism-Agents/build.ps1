#!/usr/bin/env pwsh
<#
.SYNOPSIS
    The one entry point of Prism-Agents' build, for a developer and for the pipeline
    (design/Prism-Agents/implementation/00-solution-structure-and-bootstrap.md, section 6). A target exits non-zero on failure.
.EXAMPLE
    ./build.ps1 gateway-feed
    ./build.ps1 verify
    ./build.ps1 test-unit -Project Prism.Agents.Tests
    ./build.ps1 workflow-feed; ./build.ps1 probe -Integration
    ./build.ps1 coverage-gate -ChangedSince origin/master
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('restore', 'build', 'format', 'test-unit', 'test-component', 'test-conformance', 'test-integration', 'test-security', 'test-durability',
        'test-samples', 'bench', 'architecture', 'api-baseline', 'licences', 'coverage-gate', 'mutation', 'verify', 'probe', 'release-check', 'status',
        'vulnerability', 'docs', 'gate-tests', 'gateway-feed', 'workflow-feed')]
    [string] $Target = 'verify',
    [string] $Project,
    [string[]] $Projects,
    [switch] $Integration,
    [string] $Configuration = 'Debug',
    # coverage-gate: also hold the lines this branch changed since its merge base with this ref to 90%. mutation: mutate only files changed since it.
    [string] $ChangedSince,
    # api-baseline: first add every new public member to the project's PublicAPI.Unshipped.txt.
    [switch] $Update
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$solution = 'Prism.Agents.slnx'
$framework = 'net11.0'
# The plan, the requirements, the design and their tools live in the suite's design folder (design/Prism-Agents). The targets that read the
# plan (status, release-check, docs) say so when it is not there.
$planRoot = Join-Path $PSScriptRoot '../design/Prism-Agents'
function Assert-PlanRoot {
    if (-not (Test-Path (Join-Path $planRoot 'implementation/STATUS.md'))) {
        throw "The plan is not here ($planRoot): status, release-check and docs run in the Prism-AI monorepo, where design/Prism-Agents holds it."
    }
}
Import-Module (Join-Path $PSScriptRoot 'build/scripts/Gates.psm1') -Force

function Invoke-Step([string] $Name, [scriptblock] $Body) {
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
}

# The test projects: every folder under tests/ with a project of its name. The behaviour probe Prism.Agents.FrameworkProbe is a console
# program, not a test project; Prism.Agents.Probe holds its tests (WP-0.5).
function Get-TestProjects([string] $Pattern = '*') {
    Get-ChildItem tests -Directory | Where-Object { $_.Name -like $Pattern -and $_.Name -ne 'Prism.Agents.FrameworkProbe' -and (Test-Path (Join-Path $_.FullName "$($_.Name).csproj")) } |
        ForEach-Object { $_.Name }
}

# The source projects that ship as packages, each with its public-API baseline.
function Get-PackableProjects { Get-ChildItem src -Directory | Where-Object { Test-Path "src/$($_.Name)/PublicAPI.Shipped.txt" } | ForEach-Object Name }

# The test executable of a project: the apphost has no extension outside Windows.
function Get-TestExecutable([string] $Name) { Join-Path "tests/$Name/bin/$Configuration/$framework" ($IsWindows ? "$Name.exe" : $Name) }

function Build-TestProject([string] $Name) {
    dotnet build "tests/$Name" -c $Configuration -v q --nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "build of $Name failed" }
}

# Runs test projects' executables, filtered by the trait Category (design 13, section 2).
function Invoke-Tier([string[]] $Categories, [string[]] $Names) {
    $failed = @()
    foreach ($name in $Names) {
        if (-not (Test-Path "tests/$name/$name.csproj")) { throw "There is no test project tests/$name." }
        $exe = Get-TestExecutable $name
        if (-not (Test-Path $exe)) { Build-TestProject $name }
        $filters = $Categories | ForEach-Object { '--filter-trait'; "Category=$_" }
        Write-Host "--- $name ($($Categories -join ', '))"
        & $exe @filters --progress off
        if ($LASTEXITCODE -eq 8) { Write-Host "    no test of this tier in $name" }
        elseif ($LASTEXITCODE -ne 0) { $failed += $name }
    }
    if ($failed.Count -gt 0) { throw "Tests failed in: $($failed -join ', ')" }
}

function Select-Projects([string[]] $Default) {
    if ($Project) { return @($Project) }
    if ($Projects) { return $Projects }
    return $Default
}

function Stop-NotYetAvailable([string] $What, [string] $WorkPackage) {
    throw "$What is not yet available: it arrives with $WorkPackage (design/Prism-Agents/implementation/STATUS.md)."
}

# Copies the packages of another component of the suite into build/local-feed, and drops the copies of an earlier pack at the same
# version from the global packages folder, so that the next restore takes these (document 00, section 2).
function Publish-ToLocalFeed([string] $Source, [string] $Prefix) {
    $feed = Join-Path $PSScriptRoot 'build/local-feed'
    New-Item -ItemType Directory -Force -Path $feed | Out-Null
    Get-ChildItem $feed -Filter "$Prefix*.nupkg" -ErrorAction SilentlyContinue | Remove-Item -Force
    $packages = @(Get-ChildItem $Source -Filter "$Prefix*.nupkg")
    if ($packages.Count -eq 0) { throw "No $Prefix packages in $Source." }
    $packages | Copy-Item -Destination $feed
    $global = $env:NUGET_PACKAGES ?? (Join-Path $HOME '.nuget/packages')
    Get-ChildItem $global -Directory -Filter "$($Prefix.ToLowerInvariant())*" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
    Write-Host "$($packages.Count) $Prefix package(s) copied to build/local-feed: $(($packages | ForEach-Object Name) -join ', ')"
}

switch ($Target) {
    'restore' { Invoke-Step 'restore' { dotnet restore $solution } }
    'build' { Invoke-Step 'build' { dotnet build $solution -c $Configuration --nologo -warnaserror } }
    'format' { Invoke-Step 'format' { dotnet format $solution --verify-no-changes --severity error } }
    'test-unit' { Invoke-Tier @('Unit') (Select-Projects (Get-TestProjects)) }
    'test-component' { Invoke-Tier @('Component') (Select-Projects (Get-TestProjects)) }
    'test-conformance' {
        # In memory on every pull request; with -Integration, the suites on PostgreSQL, Prism AI Workflow and a container engine too.
        $names = Select-Projects (Get-TestProjects | Where-Object { $_ -notin 'Prism.Agents.IntegrationTests', 'Prism.Agents.PrismWorkflow.Probe' -or $Integration })
        Invoke-Tier @('Conformance') $names
    }
    'test-integration' {
        # PostgreSQL in a container (PRISM_AGENTS_POSTGRES_IMAGE, postgres:17-alpine by default) and Prism AI Workflow embedded. The PostgreSQL
        # stores' own test project holds the one integration class that reads the stores' internal statements (RunReaderTests, WP-3.2).
        $names = Select-Projects @(Get-TestProjects | Where-Object { $_ -in 'Prism.Agents.IntegrationTests', 'Prism.Agents.Stores.PostgreSql.Tests', 'Prism.Agents.PrismWorkflow.Probe' })
        if ($names.Count -eq 0) { Stop-NotYetAvailable 'test-integration' 'WP-0.6 (the probe on Prism AI Workflow) and WP-3.1' }
        Invoke-Tier @('Integration') $names
    }
    'test-security' {
        # TCK-TENANCY and the role and audit tests (WP-3.5, design 13 section 8): in memory, and on PostgreSQL in a container.
        Invoke-Tier @('Security') (Select-Projects @(Get-TestProjects | Where-Object { $_ -in 'Prism.Agents.Conformance.Tests', 'Prism.Agents.IntegrationTests' }))
    }
    'test-durability' { Stop-NotYetAvailable 'test-durability' 'WP-4.13' }
    'test-samples' { Stop-NotYetAvailable 'test-samples' 'WP-8.9 (the samples)' }
    'bench' {
        # The perf tier (WP-3.2's store time of a step). Its budget is judged on the reference deployment of design 13, section 9, where
        # PRISM_AGENTS_REFERENCE_DEPLOYMENT=1 is set (WP-9.1); elsewhere the tests report their numbers.
        Invoke-Tier @('Perf') (Select-Projects @('Prism.Agents.IntegrationTests'))
    }
    'probe' {
        # The framework probe (WP-0.5, PLT-8): every behaviour B1 to B11 of design 04, section 12, as tests, and the statements of the probe
        # compared with the record of the pinned framework version (tests/Prism.Agents.Probe/results/<version>/summary.txt).
        Invoke-Tier @('Unit') @('Prism.Agents.Probe')
        # With -Integration, also the probe on Prism AI Workflow (WP-0.6): the questions P1 to P16 of design 08, section 6, against the
        # PrismAI.Workflow packages of build/local-feed (workflow-feed first), compared with the record of that version
        # (tests/Prism.Agents.PrismWorkflow.Probe/results/<version>/summary.txt). About four minutes; test-integration runs it too.
        if ($Integration) { Invoke-Tier @('Integration') @('Prism.Agents.PrismWorkflow.Probe') }
    }
    'architecture' { Invoke-Tier @('Unit') @('Prism.Agents.ArchitectureTests') }
    'api-baseline' {
        # The public-API baseline of every package (EXT-5): PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt beside each project, checked by
        # Microsoft.CodeAnalysis.PublicApiAnalyzers with RS0016 (a member missing) and RS0017 (a member gone) as errors. -Update adds new members
        # to Unshipped (the analyzer's code fix, applied by dotnet format); moving them to Shipped is a release step.
        $packable = @(Get-PackableProjects)
        if ($Update) {
            foreach ($name in $packable) {
                Write-Host "--- $name (updating PublicAPI.Unshipped.txt)"
                foreach ($pass in 1..2) { dotnet format analyzers "src/$name/$name.csproj" --diagnostics RS0016 --severity info | Out-Null }
            }
        }
        $failed = @()
        foreach ($name in $packable) {
            $output = dotnet build "src/$name/$name.csproj" -c $Configuration --nologo -v q -warnaserror --no-incremental 2>&1
            # Only the project's own diagnostics: a project it references reports its own when that project is checked.
            $api = @($output | Select-String -Pattern 'RS00(16|17|26|27|36|37|41)' | Where-Object { $_.Line -match ([regex]::Escape("$name.csproj") + '\]\s*$') } | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique)
            if ($api.Count -gt 0) { $failed += $name; Write-Host "--- ${name}: $($api.Count) public-API diagnostic(s)" -ForegroundColor Red; $api | Select-Object -First 20 | Out-Host }
            elseif ($LASTEXITCODE -ne 0 -and -not ($output | Select-String -Pattern 'RS00(16|17|26|27|36|37|41)')) { throw "build of $name failed for a reason other than the public API:`n$($output -join "`n")" }
            else { Write-Host "--- ${name}: public API matches the baseline" }
        }
        if ($failed.Count -gt 0) { throw "The public API differs from the baseline in: $($failed -join ', '). Run ./build.ps1 api-baseline -Update for a new member, and review the change." }
    }
    'licences' {
        # Every package of the restore graph, direct and transitive, against build/licences.allow.json (NFR-LIC-2); writes THIRD-PARTY-NOTICES.txt (NFR-LIC-3).
        Invoke-Step 'licences' {
            $policy = Get-Content build/licences.allow.json -Raw | ConvertFrom-Json
            $allowed = @($policy.licences)
            $testOnly = @($policy.PSObject.Properties['testOnly'] ? ($policy.testOnly | ForEach-Object id) : @())
            $listing = dotnet list $solution package --include-transitive --format json
            if ($LASTEXITCODE -ne 0) { throw 'dotnet list package failed' }
            $root = $env:NUGET_PACKAGES ?? (Join-Path $HOME '.nuget/packages')
            $seen = @{}
            foreach ($p in ($listing | ConvertFrom-Json).projects) {
                foreach ($f in @($p.PSObject.Properties['frameworks'] ? $p.frameworks : @())) {
                    $all = @(); if ($f.PSObject.Properties['topLevelPackages']) { $all += $f.topLevelPackages }; if ($f.PSObject.Properties['transitivePackages']) { $all += $f.transitivePackages }
                    foreach ($pkg in $all) {
                        if ($pkg.id -like 'PrismAI.*') { continue }  # the suite's own packages, Apache-2.0, from build/local-feed
                        $key = "$($pkg.id)/$($pkg.resolvedVersion)"
                        if (-not $seen.ContainsKey($key)) {
                            $seen[$key] = [pscustomobject]@{ Id = $pkg.id; Version = $pkg.resolvedVersion; Licence = (Get-PackageLicence -Id $pkg.id -Version $pkg.resolvedVersion -PackagesRoot $root); Projects = [System.Collections.Generic.List[string]]::new() }
                        }
                        $seen[$key].Projects.Add([System.IO.Path]::GetRelativePath($PSScriptRoot, $p.path))
                    }
                }
            }
            $packages = @($seen.Values | Sort-Object Id, Version)
            $lines = @('Third-party packages of Prism-Agents', 'Generated by build.ps1 licences from the restored packages of Prism.Agents.slnx (direct and transitive, every project including tests).', '')
            $lines += $packages | ForEach-Object {
                $scope = if (-not ($_.Projects | Where-Object { $_ -notmatch '^tests[\\/]' })) { ' (tests only, not shipped)' } else { '' }
                '{0} {1} - {2}{3}' -f $_.Id, $_.Version, ($_.Licence ?? 'UNKNOWN'), $scope
            }
            Set-Content THIRD-PARTY-NOTICES.txt $lines -Encoding utf8
            Write-Host "$($packages.Count) packages written to THIRD-PARTY-NOTICES.txt"
            $bad = @(Test-Licences -Packages $packages -Allowed $allowed -TestOnly $testOnly)
            if ($bad.Count -gt 0) { Write-Host ("Packages whose licence is not on the allow-list (build/licences.allow.json):`n  " + ($bad -join "`n  ")) -ForegroundColor Red; $global:LASTEXITCODE = 1; return }
            $global:LASTEXITCODE = 0
        }
    }
    'coverage-gate' {
        # Lines and branches of every source project, merged over the unit, component and in-memory conformance tiers (document 00, section 8).
        # A line covered only by an integration test does not count towards the core thresholds; -Integration adds that tier for the adapters.
        $excluded = @('Prism.Agents.Probe', 'Prism.Agents.ArchitectureTests', 'Prism.Agents.PrismWorkflow.Probe', 'Prism.Agents.Benchmarks') + @(if (-not $Integration) { 'Prism.Agents.IntegrationTests' })
        $names = Select-Projects (Get-TestProjects | Where-Object { $_ -notin $excluded })
        $traitFilters = @('--filter-not-trait', 'Category=Perf', '--filter-not-trait', 'Category=Live') + @(if (-not $Integration) { '--filter-not-trait', 'Category=Integration' })
        $out = Join-Path $PSScriptRoot 'TestResults/coverage'
        Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
        $failedRuns = @()
        foreach ($name in $names) {
            $exe = Get-TestExecutable $name
            if (-not (Test-Path $exe)) { Build-TestProject $name }
            Write-Host "--- $name (coverage)"
            & $exe --coverage --coverage-output-format cobertura --coverage-output "$name.cobertura.xml" --results-directory $out --progress off @traitFilters --timeout 15m
            if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 8) { $failedRuns += $name }
        }
        if ($failedRuns.Count -gt 0) { throw "Tests failed in: $($failedRuns -join ', ')" }
        $reports = @(Get-ChildItem $out -Recurse -Filter '*.cobertura.xml' | ForEach-Object FullName)
        $merged = Merge-Coverage -Reports $reports
        # An adapter whose code only runs against its dependency, and the database half of TCK-TENANCY (WP-3.5), are measured with -Integration
        # alone (document 00, section 8): without it they count neither for the thresholds nor for the changed lines.
        $integrationMeasured = @('Prism.Agents.Stores.PostgreSql')
        $integrationMeasuredFiles = @('*/Prism.Agents.Conformance/Isolation/TenancyConformance.cs')
        if (-not $Integration) {
            foreach ($package in @($merged.Keys)) {
                if ($package -in $integrationMeasured) { $merged.Remove($package); continue }
                foreach ($file in @($merged[$package].Keys)) { if ($integrationMeasuredFiles | Where-Object { $file -like $_ }) { $merged[$package].Remove($file) } }
            }
        }
        $thresholds = Get-CoverageThresholds -Projects @(Get-PackableProjects | Where-Object { $Integration -or $_ -notin $integrationMeasured })
        $summary = @(Get-CoverageSummary -Merged $merged | Where-Object { $thresholds.ContainsKey($_.Package) })
        $summary | Format-Table Package, @{ n = 'Lines'; e = { '{0} / {1} ({2:P1})' -f $_.Covered, $_.Valid, $_.Rate } }, @{ n = 'min'; e = { '{0:P0}' -f $thresholds[$_.Package].Lines } },
            @{ n = 'Branches'; e = { '{0} / {1} ({2:P1})' -f $_.BranchesCovered, $_.Branches, $_.BranchRate } }, @{ n = 'min '; e = { '{0:P0}' -f $thresholds[$_.Package].Branches } } -AutoSize | Out-Host
        @('| Project | Lines | Threshold | Branches | Threshold |', '|---|---|---|---|---|') + @($summary | ForEach-Object {
                '| {0} | {1} / {2} ({3:P1}) | {4:P0} | {5} / {6} ({7:P1}) | {8:P0} |' -f $_.Package, $_.Covered, $_.Valid, $_.Rate, $thresholds[$_.Package].Lines, $_.BranchesCovered, $_.Branches, $_.BranchRate, $thresholds[$_.Package].Branches
            }) | Set-Content (Join-Path $out 'summary.md')
        $problems = @(Test-CoverageThresholds -Summary $summary -Thresholds $thresholds) + @(Test-CoverageRecorded -Summary $summary -Thresholds $thresholds)
        if ($ChangedSince) {
            $base = git merge-base $ChangedSince HEAD
            if ($LASTEXITCODE -ne 0) { throw "No merge base with $ChangedSince" }
            $top = (git rev-parse --show-toplevel).Trim()
            $diff = @(git diff -U0 $base -- src)
            $changed = Get-ChangedLines -Diff $diff -Root $top
            $result = Test-ChangedLineCoverage -Merged $merged -Changed $changed
            Write-Host ('Changed lines since {0}: {1} of {2} coverable lines covered ({3:P1})' -f $base.Substring(0, 8), $result.Covered, $result.Valid, $result.Rate)
            if (-not $result.Passed) { $problems += 'Changed lines: {0:P1} covered, below 90%. Uncovered: {1}' -f $result.Rate, (($result.Missed | Select-Object -First 20) -join ', ') }
        }
        if ($problems.Count -gt 0) { throw ("Coverage gate failed:`n  " + ($problems -join "`n  ")) }
        Write-Host 'Coverage gate passed.' -ForegroundColor Green
    }
    'vulnerability' {
        # Known vulnerabilities in direct and transitive packages; High and Critical fail (NFR-SEC-3).
        $listing = dotnet list $solution package --vulnerable --include-transitive --format json
        if ($LASTEXITCODE -ne 0) { throw 'dotnet list package --vulnerable failed' }
        $found = @()
        foreach ($p in ($listing | ConvertFrom-Json).projects) {
            if (-not $p.PSObject.Properties['frameworks']) { continue }
            foreach ($f in $p.frameworks) {
                foreach ($kind in 'topLevelPackages', 'transitivePackages') {
                    if (-not $f.PSObject.Properties[$kind]) { continue }
                    foreach ($pkg in $f.$kind) { foreach ($v in @($pkg.vulnerabilities)) { if ($v) { $found += [pscustomobject]@{ Project = (Split-Path $p.path -Leaf); Package = "$($pkg.id) $($pkg.resolvedVersion)"; Severity = $v.severity; Advisory = $v.advisoryurl } } } }
                }
            }
        }
        $found = @($found | Sort-Object Package, Advisory -Unique)
        if ($found.Count -gt 0) { $found | Format-Table -AutoSize | Out-Host } else { Write-Host 'No known vulnerable packages.' }
        $blocking = @($found | Where-Object { $_.Severity -in 'High', 'Critical' })
        if ($blocking.Count -gt 0) { throw "$($blocking.Count) package(s) with a High or Critical vulnerability" }
    }
    'mutation' {
        # Stryker over the scope of build/mutation-scope.json, every area at a mutation score of at least its break (document 00, section 8).
        # -Project names another project's scope, build/mutation-scope.<project>.json, such as the stepper's in Prism.Agents (WP-1.5).
        Import-Module (Join-Path $PSScriptRoot 'build/scripts/Mutation.psm1') -Force
        $scopeFile = if ($Project) { "build/mutation-scope.$Project.json" } else { 'build/mutation-scope.json' }
        if (-not (Test-Path (Join-Path $PSScriptRoot $scopeFile))) { throw "No mutation scope for $Project ($scopeFile)" }
        $scope = Get-MutationScope -Path (Join-Path $PSScriptRoot $scopeFile) -Root $PSScriptRoot
        $out = Join-Path $PSScriptRoot 'TestResults/mutation'
        if (Test-Path $out) { Remove-Item $out -Recurse -Force }
        Invoke-Step 'tool restore' { dotnet tool restore }
        $projectDir = Split-Path (Join-Path $PSScriptRoot $scope.Project)
        $arguments = @('stryker', '--config-file', (Join-Path $PSScriptRoot 'build/stryker-config.json'), '--project', (Split-Path $scope.Project -Leaf), '--output', $out, '--skip-version-check')
        foreach ($testProject in $scope.TestProjects) { $arguments += @('--test-project', (Join-Path $PSScriptRoot $testProject)) }
        foreach ($row in $scope.Rows) { $arguments += @('--mutate', $row.Pattern) }
        if ($ChangedSince) { $arguments += "--since:$ChangedSince" }
        Push-Location $projectDir
        try { Invoke-Step 'stryker' { dotnet @arguments } } finally { Pop-Location }
        $report = Get-ChildItem $out -Recurse -Filter mutation-report.json | Select-Object -First 1
        if (-not $report) { throw "Stryker wrote no JSON report under $out" }
        $summary = Get-MutationSummary -Report $report.FullName -Scope $scope
        $summary.Areas | Format-Table Area, Detected, Valid, @{ n = 'Score'; e = { if ($null -eq $_.Score) { '-' } else { '{0:N1}%' -f $_.Score } } } -AutoSize | Out-Host
        $failing = @($summary.Areas | Where-Object { $null -ne $_.Score -and $_.Score -lt $scope.Break })
        foreach ($area in $failing) { Write-Host "Survivors in $($area.Area):`n  $(($area.Survivors | Select-Object -First 30) -join "`n  ")" -ForegroundColor Yellow }
        if ($failing.Count -gt 0) { throw ("Mutation gate failed: " + (($failing | ForEach-Object { '{0} {1:N1}%' -f $_.Area, $_.Score }) -join ', ') + " (at least $($scope.Break)% each). Report: $($report.Directory.FullName)") }
        Write-Host ('Mutation gate passed: {0:N1}% overall ({1} of {2} mutants detected).' -f $summary.Score, $summary.Detected, $summary.Valid) -ForegroundColor Green
    }
    'verify' {
        # The checks that guard the whole solution (document 00, section 6).
        & $PSCommandPath format -Configuration $Configuration
        & $PSCommandPath build -Configuration $Configuration
        & $PSCommandPath architecture -Configuration $Configuration
        & $PSCommandPath api-baseline -Configuration $Configuration
        & $PSCommandPath licences -Configuration $Configuration
    }
    'docs' {
        # The documentation build (NFR-MNT-2): relative links resolve and code fences are closed, in design/Prism-Agents and in Prism-Agents.
        # Compiling marked code samples arrives with the product documentation (WP-8.10); no sample is marked yet.
        Assert-PlanRoot
        # tests/Prism.Agents.FrameworkProbe is the behaviour probe's own folder, kept as its session wrote it (WP-0.5); its README is not checked here.
        $files = @(Get-ChildItem $planRoot, $PSScriptRoot -Recurse -Filter *.md | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|TestResults|node_modules|Prism\.Agents\.FrameworkProbe)[\\/]' } | ForEach-Object FullName)
        $problems = @(Test-MarkdownDocuments -Files $files)
        if ($problems.Count -gt 0) { throw ("Documentation check failed:`n  " + ($problems -join "`n  ")) }
        Write-Host "$($files.Count) Markdown files: every relative link resolves and every code fence is closed." -ForegroundColor Green
    }
    'gate-tests' {
        # The tests of the gates themselves (build/tests, Pester 3, WP-0.2): a report under its threshold, an unknown licence, a missing status row.
        if (-not (Get-Module -ListAvailable Pester | Where-Object { $_.Version -eq [version]'3.4.0' })) {
            Install-Module Pester -RequiredVersion 3.4.0 -Scope CurrentUser -Force -SkipPublisherCheck -AllowClobber
        }
        Import-Module Pester -RequiredVersion 3.4.0 -Force
        $result = Invoke-Pester (Join-Path $PSScriptRoot 'build/tests') -PassThru
        if ($result.FailedCount -gt 0) { throw "$($result.FailedCount) gate test(s) failed" }
    }
    'gateway-feed' {
        # Prism Gateway's packages, packed from ../Prism-Gateway, into build/local-feed (decision D14; document 00, section 2).
        $gateway = Join-Path $PSScriptRoot '../Prism-Gateway'
        if (-not (Test-Path (Join-Path $gateway 'build.ps1'))) { throw "Prism Gateway is not at $gateway." }
        Invoke-Step 'pack Prism Gateway' { & (Join-Path $gateway 'build.ps1') pack-local }
        Publish-ToLocalFeed -Source (Join-Path $gateway 'build/local-feed') -Prefix 'PrismAI.Gateway'
    }
    'workflow-feed' {
        # Prism AI Workflow's packages, packed from ../Prism-Workflow, into build/local-feed (WP-0.6; document 00, section 2).
        $workflow = Join-Path $PSScriptRoot '../Prism-Workflow'
        if (-not (Test-Path (Join-Path $workflow 'Prism.Workflows.slnx'))) { throw "Prism AI Workflow is not at $workflow." }
        $staging = Join-Path $PSScriptRoot 'build/local-feed/.workflow'
        Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
        # Built first, then packed without a build: packing its solution in one step does not find the assemblies it has just built (NU5026).
        Invoke-Step 'build Prism AI Workflow' { dotnet build (Join-Path $workflow 'Prism.Workflows.slnx') -c Release --nologo -v q }
        Invoke-Step 'pack Prism AI Workflow' { dotnet pack (Join-Path $workflow 'Prism.Workflows.slnx') -c Release --no-build -o $staging --nologo }
        Publish-ToLocalFeed -Source $staging -Prefix 'PrismAI.Workflow'
        Remove-Item $staging -Recurse -Force
    }
    'release-check' {
        # The release criteria that a script can check; WP-9.7 completes them.
        Assert-PlanRoot
        $failures = @(Invoke-ReleaseCheck -Root $PSScriptRoot -PlanRoot $planRoot -Configuration $Configuration)
        Write-Host 'Report written to build/release/release-report.md'
        if ($failures.Count -gt 0) { throw ("Release check failed:`n  " + ($failures -join "`n  ")) }
        Write-Host 'Release check passed.' -ForegroundColor Green
    }
    'status' {
        # STATUS.md has a row with a status for every work package, and the traceability matrix a row for every requirement.
        Assert-PlanRoot
        $problems = @(Test-StatusRows -StatusPath (Join-Path $planRoot 'implementation/STATUS.md') -ImplementationDirectory (Join-Path $planRoot 'implementation')) +
            @(Test-MatrixRows -RequirementsPath (Join-Path $planRoot 'product/requirements/system-requirements.md') -MatrixPath (Join-Path $planRoot 'implementation/11-traceability-matrix.md'))
        if ($problems.Count -gt 0) { throw ("Status check failed:`n  " + ($problems -join "`n  ")) }
        Write-Host 'Every work package has a status row and every requirement a matrix row.' -ForegroundColor Green
    }
}
