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
    ./build.ps1 rag-feed
    ./build.ps1 coverage-gate -ChangedSince origin/master
    ./build.ps1 pack-local
    ./build.ps1 release -Version 1.0.0-rc.1
    ./build.ps1 release -Version 1.0.0-rc.1 -Images -Registry ghcr.io/example
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('restore', 'build', 'format', 'test-unit', 'test-component', 'test-conformance', 'test-integration', 'test-security', 'test-durability',
        'test-samples', 'bench', 'architecture', 'api-baseline', 'licences', 'coverage-gate', 'mutation', 'verify', 'probe', 'release-check', 'status',
        'vulnerability', 'docs', 'gate-tests', 'gateway-feed', 'workflow-feed', 'rag-feed',
        'pack', 'pack-local', 'package-check', 'bom', 'signatures', 'release-notes', 'api-ship', 'release', 'sandbox-image', 'sandbox-image-scan',
        'executor-image', 'executor-image-scan', 'host-image', 'host-image-scan', 'release-images', 'sandbox-image-defaults', 'publish-images',
        'webui', 'webui-test', 'webui-typegen-check', 'webui-licences')]
    [string] $Target = 'verify',
    # pack, release, release-notes: the version of the release, from its tag agents-v<version> (WP-9.6). Without it, pack uses Directory.Build.props.
    [string] $Version,
    # signatures: fail on an unsigned package (publishing). Signing itself is deferred (the owner's decision of 2026-12-23).
    [switch] $RequireSignatures,
    [string] $Project,
    [string[]] $Projects,
    [switch] $Integration,
    [string] $Configuration = 'Debug',
    # coverage-gate: also hold the lines this branch changed since its merge base with this ref to 90%. mutation: mutate only files changed since it.
    [string] $ChangedSince,
    # api-baseline: first add every new public member to the project's PublicAPI.Unshipped.txt.
    [switch] $Update,
    # sandbox-image, executor-image: the platforms to build the image for (WP-6.7, WP-9.6); linux/amd64 by default. release-images: those of
    # a release, linux/amd64 and linux/arm64, unless given.
    [string[]] $Platforms = @('linux/amd64'),
    # sandbox-image, executor-image: build each platform twice, the second time without the cache, and fail when the digests differ.
    [switch] $Verify,
    # release: also build, verify, scan and archive the images (release-images), which needs a container engine with BuildKit (WP-9.6).
    [switch] $Images,
    # release-images, sandbox-image-defaults, publish-images: the registry and namespace the images are published under, such as
    # ghcr.io/example; the images are <Registry>/prism-agents-sandbox and <Registry>/prism-agents-executor.
    [string] $Registry,
    # publish-images: check everything and print the pushes without making them. sandbox-image-defaults: write a copy, not the source.
    [switch] $DryRun,
    # release-check: the folder of the candidate's TRX test results; TestResults/candidate, where the test targets write them, when not given.
    [string] $Results
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$solution = 'Prism.Agents.slnx'
$framework = 'net11.0'
# The plan, the requirements, the design and their tools live in the suite's design folder (design/Prism-Agents). The targets that read the
# plan (status, release-check, docs) say so when it is not there.
$planRoot = Join-Path $PSScriptRoot '../../design/Prism-Agents'
function Assert-PlanRoot {
    if (-not (Test-Path (Join-Path $planRoot 'implementation/STATUS.md'))) {
        throw "The plan is not here ($planRoot): status, release-check and docs run in the Prism-AI monorepo, where design/Prism-Agents holds it."
    }
}
Import-Module (Join-Path $PSScriptRoot 'build/scripts/Gates.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'build/scripts/Release.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'build/scripts/Images.psm1') -Force

function Invoke-Step([string] $Name, [scriptblock] $Body) {
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
}

# The test projects: every folder under tests/ with a project of its name. The behaviour probe Prism.Agents.FrameworkProbe is a console
# program, not a test project; Prism.Agents.Probe holds its tests (WP-0.5). So is Prism.Agents.Benchmarks, which bench runs (WP-9.1).
function Get-TestProjects([string] $Pattern = '*') {
    Get-ChildItem tests -Directory | Where-Object { $_.Name -like $Pattern -and $_.Name -notin 'Prism.Agents.FrameworkProbe', 'Prism.Agents.Benchmarks' -and (Test-Path (Join-Path $_.FullName "$($_.Name).csproj")) } |
        ForEach-Object { $_.Name }
}

# The source projects that ship as packages, each with its public-API baseline.
function Get-PackableProjects { Get-ChildItem src -Directory | Where-Object { Test-Path "src/$($_.Name)/PublicAPI.Shipped.txt" } | ForEach-Object Name }

# The packages of a release of version 1.0: every packable project but the previews that build/dependency-rules.json names (WP-7.5; design 01,
# section 3, rule 4). A preview is versioned apart and builds from a solution filter of its own; its API baseline and coverage are still checked.
function Get-ReleaseProjects {
    Select-ReleaseProjects -Packable @(Get-PackableProjects) -Rules (Get-Content build/dependency-rules.json -Raw)
}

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
        # Each run writes its results as TRX, which release-check reads as the candidate's results (WP-9.7).
        $trx = @('--report-xunit-trx', '--report-xunit-trx-filename', "$name.$($Categories -join '-').trx", '--results-directory', (Join-Path $PSScriptRoot 'TestResults/candidate'))
        & $exe @filters @trx --progress off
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

# Release engineering (WP-9.6). The release's outputs go under build/release (not in git): packages/, bom/, the reports and the notes.
$releaseRoot = Join-Path $PSScriptRoot 'build/release'
$releasePackages = Join-Path $releaseRoot 'packages'

# Packs every project of a release of src/ (Get-ReleaseProjects) in Release, as a continuous-integration build, into a folder: with a version,
# that version and the tag's name as the branch Source Link records. The build happens under an artifacts folder of its own, apart from
# the bin/ and obj/ folders of the tree, and every entry of every package is stamped with the commit's time, so that two packs of one commit
# are byte-identical.
# Package validation (EnablePackageValidation, Directory.Build.props) compares each package with the same package of the previous release,
# when there is one and the package was in it.
function Invoke-ReleasePack([string] $Output, [string] $ArtifactsPath, [string] $PackVersion, [string] $Baseline) {
    New-Item -ItemType Directory -Force -Path $Output | Out-Null
    Get-ChildItem $Output -File -Filter 'PrismAI.Agents*' -ErrorAction SilentlyContinue | Where-Object Extension -in '.nupkg', '.snupkg' | Remove-Item -Force
    $properties = @('-p:ContinuousIntegrationBuild=true')
    if ($PackVersion) { $properties += @("-p:Version=$PackVersion", "-p:RepositoryBranch=refs/tags/agents-v$PackVersion") }
    $prefix = git rev-parse --show-prefix 2>$null
    foreach ($packable in Get-ReleaseProjects) {
        $validation = @(if ($Baseline) {
                git cat-file -e "agents-v$($Baseline):$($prefix)src/$packable/PublicAPI.Shipped.txt" 2>$null
                if ($LASTEXITCODE -eq 0) { "-p:PackageValidationBaselineVersion=$Baseline" }
            })
        Invoke-Step "pack $packable" { dotnet pack "src/$packable/$packable.csproj" -c Release -o $Output --artifacts-path $ArtifactsPath --nologo -v q @properties @validation }
    }
    $time = git log -1 --format=%cI 2>$null
    $stamp = if ($LASTEXITCODE -eq 0 -and $time) { [DateTimeOffset]::Parse($time, [Globalization.CultureInfo]::InvariantCulture) } else { [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero) }
    $files = @(Get-ChildItem $Output -File -Filter 'PrismAI.Agents*' | Where-Object Extension -in '.nupkg', '.snupkg')
    foreach ($file in $files) { Set-ZipTimestamp -Path $file.FullName -Timestamp $stamp }
    Write-Host "$($files.Count) package(s) in $([System.IO.Path]::GetRelativePath($PSScriptRoot, $Output)), stamped $($stamp.ToString('u'))"
}

function Assert-ReleaseVersion {
    if (-not $Version) { throw "$Target needs -Version, the version of the release tag agents-v<version>." }
    $check = Get-ReleaseVersionProblems -Root $PSScriptRoot -Version $Version -Projects @(Get-ReleaseProjects)
    if ($check.Problems.Count -gt 0) { throw ("The version $Version cannot be released:`n  " + ($check.Problems -join "`n  ")) }
    Write-Host "Version $Version$(if ($check.Previous) { ", after $($check.Previous)" } else { ', the first release' }); $($check.Unshipped) public-API entries unshipped."
    $check
}

# The operator console's steps (WP-8.11), run in its folder with npm: 'ci' installs from the lock file, 'install' only when nothing is installed.
function Invoke-WebUI([string[]] $Steps) {
    Push-Location src/Prism.Agents.WebUI.Operator
    try {
        foreach ($step in $Steps) {
            switch ($step) {
                'ci' { Invoke-Step 'webui: npm ci' { npm ci --no-audit --no-fund } }
                'install' { if (-not (Test-Path node_modules)) { Invoke-Step 'webui: npm ci' { npm ci --no-audit --no-fund } } }
                'typegen' { Invoke-Step 'webui: API types current' { npm run typegen:check } }
                'typecheck' { Invoke-Step 'webui: typecheck' { npm run typecheck } }
                'test' { Invoke-Step 'webui: tests' { npm test } }
                'licences' { Invoke-Step 'webui: licences' { npm run licences:check } }
                'build' { Invoke-Step 'webui: build' { npm run build } }
            }
        }
    }
    finally { Pop-Location }
}

switch ($Target) {
    'restore' { Invoke-Step 'restore' { dotnet restore $solution } }
    'build' { Invoke-Step 'build' { dotnet build $solution -c $Configuration --nologo -warnaserror } }
    'format' { Invoke-Step 'format' { dotnet format $solution --verify-no-changes --severity error } }
    'test-unit' { Invoke-Tier @('Unit') (Select-Projects (Get-TestProjects)) }
    'test-component' { Invoke-Tier @('Component') (Select-Projects (Get-TestProjects)) }
    'test-conformance' {
        # In memory on every pull request; with -Integration, the suites on PostgreSQL, Prism AI Workflow and a container engine too.
        $names = Select-Projects (Get-TestProjects | Where-Object { $_ -notin 'Prism.Agents.IntegrationTests', 'Prism.Agents.PrismWorkflow.Probe', 'Prism.Agents.Sandbox.Container.Tests', 'Prism.Agents.DurabilityTests' -or $Integration })
        Invoke-Tier @('Conformance') $names
    }
    'test-integration' {
        # PostgreSQL in a container (PRISM_AGENTS_POSTGRES_IMAGE, postgres:17-alpine by default) and Prism AI Workflow embedded. The PostgreSQL
        # stores' own test project holds the one integration class that reads the stores' internal statements (RunReaderTests, WP-3.2).
        # The container provider's tests need a container engine with the images its settings pin (WP-6.2), and so does TCK-EXECUTOR on the
        # executor service over the container provider (WP-6.6), and TCK-SANDBOX on the remote provider against that executor (WP-6.9's remote cell).
        # The cell of the sandbox matrix is chosen by PRISM_AGENTS_SANDBOX_RUNTIME (runsc for gVisor) and PRISM_AGENTS_SANDBOX_ENGINE (Podman's socket).
        $names = Select-Projects @(Get-TestProjects | Where-Object { $_ -in 'Prism.Agents.IntegrationTests', 'Prism.Agents.Stores.PostgreSql.Tests', 'Prism.Agents.PrismWorkflow.Probe', 'Prism.Agents.Sandbox.Container.Tests', 'Prism.Agents.Sandbox.Executor.Tests', 'Prism.Agents.Sandbox.Remote.Tests' })
        if ($names.Count -eq 0) { Stop-NotYetAvailable 'test-integration' 'WP-0.6 (the probe on Prism AI Workflow) and WP-3.1' }
        Invoke-Tier @('Integration') $names
    }
    'test-security' {
        # TCK-TENANCY and the role and audit tests (WP-3.5, design 13 section 8): in memory, and on PostgreSQL in a container. The transport security
        # of the outbound guard (WP-2.6), the sandbox escape set on the container engine (WP-6.2), and the prompt-injection fixtures as tool
        # results (WP-2.4), which run on the core's component rig; the capture of an MCP server's credential and the fixtures in an MCP server's
        # descriptions and results (WP-2.7), against the in-process MCP server. The escape set on every cell of the sandbox matrix: the container
        # provider, and the remote provider against the executor over it (WP-6.9); the security review's tests (WP-9.4).
        Invoke-Tier @('Security') (Select-Projects @(Get-TestProjects | Where-Object { $_ -in 'Prism.Agents.Conformance.Tests', 'Prism.Agents.IntegrationTests', 'Prism.Agents.Sandbox.Container.Tests', 'Prism.Agents.Sandbox.Remote.Tests', 'Prism.Agents.Tests', 'Prism.Agents.Mcp.Tests' }))
    }
    'test-durability' {
        # The durability tier (WP-4.13; design 13, section 10): two host processes of the Prism AI Workflow host over shared stores, a process
        # killed at every write of the reference scenarios, the replay table, a restart at each state, optional components that fail. On the
        # in-memory stores; with -Integration, the same on PostgreSQL in a container, with TCK-RUNHOST's durable cases and a damaged checkpoint.
        # The list of enumerated writes is tests/Prism.Agents.DurabilityTests/enumerated-writes.txt (PRISM_AGENTS_UPDATE_WRITES=1 rewrites it).
        Invoke-Tier (@('Durability') + @(if ($Integration) { 'Integration' })) (Select-Projects @('Prism.Agents.DurabilityTests'))
    }
    'test-samples' {
        # The samples (WP-8.9; design 13, section 2): tests/Prism.Agents.SampleTests builds every sample under samples/ and runs each as its own
        # process with the scripted model, with no key and no network, and compares the quick start's code in docs/getting-started/quick-start.md
        # with the sample's; the tier Samples of the other projects too (ThirdPartyProviderSampleTests of WP-1.4). Built first, so that a changed
        # sample is the one run. With -Integration, also the samples' real modes: the code interpreter's Python on a container engine and the
        # durable approvals' two processes on PostgreSQL in a container.
        $names = Select-Projects @('Prism.Agents.SampleTests', 'Prism.Agents.Tests')
        foreach ($name in $names) { Build-TestProject $name }
        Invoke-Tier @('Samples') $names
        if ($Integration -and 'Prism.Agents.SampleTests' -in $names) { Invoke-Tier @('Integration') @('Prism.Agents.SampleTests') }
    }
    'bench' {
        # The perf tier (WP-9.1; design 13, section 9; build/reference-deployment/README.md). First the budget run of NFR-PERF-1 and NFR-PERF-2
        # in Release, which writes build/reference-deployment/results/report.json; when the previous report is beside it as report.previous.json
        # (the weekly pipeline puts it there), a measure more than 15% slower fails. Then the perf tests on PostgreSQL in a container:
        # the store time of a step, the fairness profile (NFR-SCL-3), 1,000 runs waiting on I/O (NFR-PERF-3) and the load profile on one worker
        # and on two (NFR-SCL-1, NFR-PERF-4). Budgets are enforced where PRISM_AGENTS_REFERENCE_DEPLOYMENT=1 is set; elsewhere the numbers are
        # reported. BenchmarkDotNet's micro-benchmarks run apart: dotnet run -c Release --project tests/Prism.Agents.Benchmarks -- --filter '*'.
        $results = Join-Path $PSScriptRoot 'build/reference-deployment/results'
        $report = Join-Path $results 'report.json'
        Invoke-Step 'bench: build' { dotnet build tests/Prism.Agents.Benchmarks -c Release -v q --nologo }
        Invoke-Step 'bench: budget run' { dotnet "tests/Prism.Agents.Benchmarks/bin/Release/$framework/Prism.Agents.Benchmarks.dll" --report $report }
        $previous = Join-Path $results 'report.previous.json'
        if (Test-Path $previous) { Invoke-Step 'bench: regression' { dotnet "tests/Prism.Agents.Benchmarks/bin/Release/$framework/Prism.Agents.Benchmarks.dll" --compare $previous $report } }
        Invoke-Tier @('Perf') (Select-Projects @('Prism.Agents.IntegrationTests', 'Prism.Agents.DurabilityTests'))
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
                # A sample is not shipped either (WP-7.4): samples/ is read as tests/ is.
                $scope = if (-not ($_.Projects | Where-Object { $_ -notmatch '^(tests|samples)[\\/]' })) { ' (tests only, not shipped)' } else { '' }
                '{0} {1} - {2}{3}' -f $_.Id, $_.Version, ($_.Licence ?? 'UNKNOWN'), $scope
            }
            # LF on every platform: the file is packed into every package, which must be the same bytes wherever it is built (WP-9.6).
            [System.IO.File]::WriteAllText((Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt'), (($lines -join "`n") + "`n"))
            Write-Host "$($packages.Count) packages written to THIRD-PARTY-NOTICES.txt"
            $bad = @(Test-Licences -Packages $packages -Allowed $allowed -TestOnly $testOnly)
            if ($bad.Count -gt 0) { Write-Host ("Packages whose licence is not on the allow-list (build/licences.allow.json):`n  " + ($bad -join "`n  ")) -ForegroundColor Red; $global:LASTEXITCODE = 1; return }
            $global:LASTEXITCODE = 0
        }
    }
    'coverage-gate' {
        # Lines and branches of every source project, merged over the unit, component and in-memory conformance tiers (document 00, section 8).
        # A line covered only by an integration test does not count towards the core thresholds; -Integration adds that tier for the adapters.
        $excluded = @('Prism.Agents.Probe', 'Prism.Agents.ArchitectureTests', 'Prism.Agents.PrismWorkflow.Probe', 'Prism.Agents.Benchmarks', 'Prism.Agents.DurabilityTests') + @(if (-not $Integration) { 'Prism.Agents.IntegrationTests', 'Prism.Agents.Sandbox.Container.Tests' })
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
        $integrationMeasured = @('Prism.Agents.Stores.PostgreSql', 'Prism.Agents.Sandbox.Container')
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
        # Known vulnerabilities in direct and transitive packages of the solution; High and Critical fail (NFR-SEC-3) unless
        # build/release/vulnerability-exceptions.json records an exception that has not expired (WP-9.6). package-check scans the packages' graph.
        $listing = dotnet list $solution package --vulnerable --include-transitive --format json
        if ($LASTEXITCODE -ne 0) { throw 'dotnet list package --vulnerable failed' }
        $found = @(ConvertFrom-VulnerabilityListing -Json ($listing -join "`n"))
        if ($found.Count -gt 0) { $found | Format-Table Project, Package, Severity, Advisory -AutoSize | Out-Host } else { Write-Host 'No known vulnerable packages.' }
        $verdict = Test-VulnerabilityFindings -Findings $found -Exceptions (Get-VulnerabilityExceptions -Path (Join-Path $PSScriptRoot 'build/release/vulnerability-exceptions.json'))
        foreach ($x in $verdict.Excepted) { Write-Host "Excepted until its recorded expiry: $($x.Package), $($x.Advisory)" -ForegroundColor Yellow }
        $blocking = @($verdict.Blocking)
        if ($blocking.Count -gt 0 -or $verdict.Problems.Count -gt 0) { throw (@("$($blocking.Count) package(s) with a High or Critical vulnerability and no exception") + @($verdict.Problems) -join "`n  ") }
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
    'webui' {
        # The operator console (src/Prism.Agents.WebUI.Operator, React; WP-8.11), as Prism Gateway's build.ps1 webui does for its console: a clean
        # install from the lock file, the generated API types against docs/reference/server-openapi.json, types, tests, the bundled packages'
        # licences and notices, then the build to src/Prism.Agents.WebUI.Operator/dist, which MapPrismAgentsOperatorConsole serves.
        Invoke-WebUI -Steps 'ci', 'typegen', 'typecheck', 'test', 'licences', 'build'
    }
    'webui-test' {
        # The console's types and component tests, against the installed packages (npm ci first when there are none).
        Invoke-WebUI -Steps 'install', 'typecheck', 'test'
    }
    'webui-typegen-check' {
        # The console's API types are those of the committed OpenAPI document: a change of the server's routes needs `npm run typegen`.
        Invoke-WebUI -Steps 'install', 'typegen'
    }
    'webui-licences' {
        # The licences of the packages the built console bundles are allowed, and its THIRD-PARTY-NOTICES.txt is current.
        Invoke-WebUI -Steps 'install', 'licences'
    }
    'docs' {
        # The documentation build (NFR-MNT-2): relative links resolve and code fences are closed, in design/Prism-Agents and in products/Prism-Agents;
        # a code block marked as a sample equals its file, or the region of its file, that is compiled (WP-8.10); then the documentation
        # tests (tests/Prism.Agents.DocumentationTests), which compile the guides' snippets and compare the generated reference pages with
        # the code (configuration, telemetry, the command-line tool, the HTTP routes, permissions, audit actions, error codes).
        Assert-PlanRoot
        # tests/Prism.Agents.FrameworkProbe is the behaviour probe's own folder, kept as its session wrote it (WP-0.5); its README is not checked here.
        # Nor are the throw-away consumers and build folders of the release (build/release/package-check, artifacts), which hold other packages' files.
        $files = @(Get-ChildItem $planRoot, $PSScriptRoot -Recurse -Filter *.md | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|TestResults|node_modules|Prism\.Agents\.FrameworkProbe|release[\\/]package-check|release[\\/]artifacts)[\\/]' } | ForEach-Object FullName)
        $problems = @(Test-MarkdownDocuments -Files $files)
        # A code block marked <!-- sample: path --> shows that file of Prism-Agents unchanged, so the quick start cannot drift from its sample (WP-8.9).
        # One marked <!-- sample: path#name --> shows the lines between '#region name' and '#endregion' of that file, without their common
        # indentation: the guides' snippets are files of tests/Prism.Agents.DocumentationTests, compiled with it (WP-8.10).
        $samples = 0
        foreach ($file in $files) {
            $text = ([System.IO.File]::ReadAllText($file)) -replace "`r`n", "`n"
            $blocks = [regex]::Matches($text, '<!-- sample: (?<path>[^ #]+)(#(?<region>[A-Za-z0-9_.-]+))? -->\n```[a-z]*\n(?<code>.*?)\n```\n', 'Singleline')
            if ([regex]::Matches($text, '(?m)^<!-- sample:').Count -ne $blocks.Count) { $problems += "${file}: a '<!-- sample: ... -->' marker is not followed at once by a code block" }
            foreach ($block in $blocks) {
                $samples++
                $shown = Join-Path $PSScriptRoot $block.Groups['path'].Value
                if (-not (Test-Path -LiteralPath $shown)) { $problems += "${file}: the sample block shows '$($block.Groups['path'].Value)', which does not exist"; continue }
                $source = ([System.IO.File]::ReadAllText($shown)) -replace "`r`n", "`n"
                if ($block.Groups['region'].Success) {
                    $name = $block.Groups['region'].Value
                    $found = [regex]::Match($source, "(?m)^[ \t]*#region $([regex]::Escape($name))[ \t]*\n(?<body>.*?)^[ \t]*#endregion[^\n]*\n", 'Singleline')
                    if (-not $found.Success) { $problems += "${file}: the sample block shows the region '$name' of $($block.Groups['path'].Value), which has none"; continue }
                    $lines = @($found.Groups['body'].Value.TrimEnd("`n") -split "`n")
                    $indent = @($lines | Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { $_.Length - $_.TrimStart().Length } | Measure-Object -Minimum).Minimum
                    $source = (($lines | ForEach-Object { if ($_.Length -ge $indent) { $_.Substring($indent) } else { $_.TrimStart() } }) -join "`n") + "`n"
                }
                if ($source -ne ($block.Groups['code'].Value + "`n")) {
                    $problems += "${file}: the sample block differs from $($block.Groups['path'].Value)$(if ($block.Groups['region'].Success) { '#' + $block.Groups['region'].Value })"
                }
            }
        }
        if ($problems.Count -gt 0) { throw ("Documentation check failed:`n  " + ($problems -join "`n  ")) }
        Write-Host "$($files.Count) Markdown files: every relative link resolves, every code fence is closed, and $samples sample blocks equal their code." -ForegroundColor Green
        Invoke-Step 'docs: the documentation tests' { dotnet test --project tests/Prism.Agents.DocumentationTests -c $Configuration --nologo }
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
    'rag-feed' {
        # Prism-RAG's .NET client, PrismAI.RAG.Client, packed from ../Prism-RAG into build/local-feed (WP-5.5; document 00, section 2), with the
        # two packages it depends on (PrismAI.RAG.Abstractions and PrismAI.RAG.SharedKernel). Only those projects are packed, with their build
        # output under build/local-feed/.rag, so that nothing is written inside Prism-RAG's tree.
        $rag = Join-Path $PSScriptRoot '../Prism-RAG/Prism-RAG'
        $projects = 'src/Clients/PrismRag.Client/PrismRag.Client.csproj', 'src/BuildingBlocks/PrismRag.Abstractions/PrismRag.Abstractions.csproj',
            'src/BuildingBlocks/PrismRag.SharedKernel/PrismRag.SharedKernel.csproj' | ForEach-Object { Join-Path $rag $_ }
        foreach ($project in $projects) { if (-not (Test-Path $project)) { throw "Prism-RAG's $([IO.Path]::GetFileNameWithoutExtension($project)) is not at $project." } }
        $staging = Join-Path $PSScriptRoot 'build/local-feed/.rag'
        Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
        foreach ($project in $projects) {
            Invoke-Step "pack $([IO.Path]::GetFileNameWithoutExtension($project))" { dotnet pack $project -c Release -o (Join-Path $staging 'packages') --artifacts-path (Join-Path $staging 'artifacts') --nologo -v q }
        }
        Publish-ToLocalFeed -Source (Join-Path $staging 'packages') -Prefix 'PrismAI.RAG'
        Remove-Item $staging -Recurse -Force
    }
    'pack' {
        # Every package, with its symbols, README, notices and Source Link, into build/release/packages (WP-9.6). With -Version, the release's
        # version, checked first: semantic, above the previous release tag, a major version for a breaking change, the API shipped for a stable one.
        $previous = if ($Version) { (Assert-ReleaseVersion).Previous } else { $null }
        Invoke-ReleasePack -Output $releasePackages -ArtifactsPath (Join-Path $releaseRoot 'artifacts/pack') -PackVersion $Version -Baseline $previous
    }
    'pack-local' {
        # The packages at the version of Directory.Build.props into build/local-feed, from where another component of the suite takes them
        # until Prism-Agents is published, as this folder takes Prism Gateway's (document 00, section 2).
        Invoke-ReleasePack -Output (Join-Path $PSScriptRoot 'build/local-feed') -ArtifactsPath (Join-Path $releaseRoot 'artifacts/local') -PackVersion $null
    }
    'package-check' {
        # The packages of build/release/packages (WP-9.6): their content (PackageContentTests); throw-away consumers that restore them from that
        # folder alone, build, and load every assembly; the licence allow-list, the notices and the vulnerability scan on the graph they bring.
        $policy = Get-Content build/licences.allow.json -Raw | ConvertFrom-Json
        $result = Invoke-PackageCheck -Root $PSScriptRoot -PackagesFolder $releasePackages -Work (Join-Path $releaseRoot 'package-check') -SuiteFeed (Join-Path $PSScriptRoot 'build/local-feed') `
            -ExpectedProjects @(Get-ReleaseProjects) -Allowed @($policy.licences) -Exceptions @(Get-VulnerabilityExceptions -Path (Join-Path $releaseRoot 'vulnerability-exceptions.json'))
        Write-Host "$($result.Packages) packages; the consumer loaded $($result.Loaded) assemblies; $($result.ThirdParty) third-party packages in their graph; $($result.Findings) known vulnerabilities. Report: build/release/package-check.md"
        if ($result.Problems.Count -gt 0) { throw ("Package check failed:`n  " + ($result.Problems -join "`n  ")) }
        Write-Host 'Package check passed.' -ForegroundColor Green
    }
    'bom' {
        # A CycloneDX bill of materials for each package (NFR-SEC-3), by the pinned tool of .config/dotnet-tools.json, into build/release/bom.
        $boms = @(New-PackageBoms -Root $PSScriptRoot -PackagesFolder $releasePackages -Work (Join-Path $releaseRoot 'package-check') -SuiteFeed (Join-Path $PSScriptRoot 'build/local-feed') -Output (Join-Path $releaseRoot 'bom'))
        $boms | Format-Table Package, Components, Bom -AutoSize | Out-Host
    }
    'signatures' {
        # Signing is deferred (the owner's decision of 2026-12-23): no package is signed yet. This reports the unsigned packages, and with
        # -RequireSignatures, as publishing will use it, fails on them.
        $files = @(Get-ChildItem $releasePackages -File -Filter 'PrismAI.Agents*.nupkg' -ErrorAction SilentlyContinue | ForEach-Object FullName)
        if ($files.Count -eq 0) { throw 'There is no package in build/release/packages: run build.ps1 pack first.' }
        $result = Test-PackageSignatures -Paths $files -Required:$RequireSignatures
        if ($result.Unsigned.Count -gt 0) { Write-Host "SIGNING PLACEHOLDER: $($result.Unsigned.Count) of $($files.Count) packages are not signed; signing is deferred until a code-signing certificate is provided (WP-9.6)." -ForegroundColor Yellow }
        # The release's images, when release-images built them (build/release/images.json): not signed either (no cosign signature yet).
        $releaseImages = @(Read-ReleaseImages -Path (Join-Path $releaseRoot 'images.json'))
        $imageResult = Test-ImageSignatures -Images $releaseImages -Required:$RequireSignatures
        if ($imageResult.Unsigned.Count -gt 0) { Write-Host "SIGNING PLACEHOLDER: $($imageResult.Unsigned.Count) of $($releaseImages.Count) images are not signed; signing is deferred with the packages' (WP-9.6)." -ForegroundColor Yellow }
        if (-not $result.Passed -or -not $imageResult.Passed) { throw "Unsigned artefacts cannot be published: $(@($result.Unsigned) + @($imageResult.Unsigned) -join ', ')" }
    }
    'sandbox-image' {
        # The default sandbox image (WP-6.7; images/sandbox/packages.md): built reproducibly into this machine's image store, pushed nowhere;
        # its digests, bases and contents written to images/sandbox/image.lock.json.
        Invoke-Step 'sandbox-image' { Invoke-Image -Root $PSScriptRoot -Name sandbox -Platforms $Platforms -Verify:$Verify | Format-Table -AutoSize | Out-Host }
    }
    'sandbox-image-scan' {
        # The vulnerability scan of the sandbox image: fails on a high or critical finding that images/sandbox/vulnerability-exceptions.txt does not accept.
        Invoke-Step 'sandbox-image-scan' { Invoke-ImageScan -Root $PSScriptRoot -Name sandbox | Out-Null }
    }
    'executor-image' {
        # The executor service's image (WP-6.6, WP-9.6; images/executor/README.md): bases pinned by digest, built reproducibly into this machine's
        # image store at this commit (and -Version), pushed nowhere; started hardened and its liveness probe answered; its digests, bases and
        # .NET runtimes written to images/executor/image.lock.json.
        Invoke-Step 'executor-image' { Invoke-Image -Root $PSScriptRoot -Name executor -Platforms $Platforms -Verify:$Verify -Version $Version -Revision (git rev-parse HEAD) | Format-Table -AutoSize | Out-Host }
    }
    'executor-image-scan' {
        # The vulnerability scan of the executor image: fails on a high or critical finding that images/executor/vulnerability-exceptions.txt does not accept.
        Invoke-Step 'executor-image-scan' { Invoke-ImageScan -Root $PSScriptRoot -Name executor | Out-Null }
    }
    'host-image' {
        # The reference host's image (WP-8.12; images/host/README.md), which deploy/ runs: bases pinned by digest, built reproducibly into this
        # machine's image store at this commit (and -Version), pushed nowhere; started hardened in Development with the offline model, its
        # liveness probe and its console answered; its digests, bases and .NET runtimes written to images/host/image.lock.json. Needs the local
        # feed (gateway-feed, workflow-feed). Not part of release-images.
        Invoke-Step 'host-image' { Invoke-Image -Root $PSScriptRoot -Name host -Platforms $Platforms -Verify:$Verify -Version $Version -Revision (git rev-parse HEAD) | Format-Table -AutoSize | Out-Host }
    }
    'host-image-scan' {
        # The vulnerability scan of the host image: fails on a high or critical finding that images/host/vulnerability-exceptions.txt does not accept.
        Invoke-Step 'host-image-scan' { Invoke-ImageScan -Root $PSScriptRoot -Name host | Out-Null }
    }
    'release-images' {
        # The images of a release (WP-9.6): each built for the release's platforms (the executor twice, the second time without the cache, at
        # this commit and version), exported as one multi-platform OCI archive whose platforms must be the images just built, scanned, and
        # given a CycloneDX bill of materials, into build/release/images with images.json; nothing pushed. Then the provider's defaults are
        # checked against the sandbox index (sandbox-image-defaults writes them before the tag): a stable release fails without them.
        $imageVersion = $Version ? $Version : (Select-Xml -Path Directory.Build.props -XPath '//Version').Node.InnerText
        $imagePlatforms = if ($PSBoundParameters.ContainsKey('Platforms')) { Split-Platforms $Platforms } else { Get-ReleasePlatforms }
        $revision = git rev-parse HEAD
        $imagesOut = Join-Path $releaseRoot 'images'
        Remove-Item $imagesOut -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force -Path $imagesOut | Out-Null
        $records = @()
        # The loop's variable is not $name: Invoke-Step's own parameter $Name would hide it inside the step's script block.
        foreach ($imageName in Get-ReleaseImageNames) {
            $stamp = if ($imageName -eq 'executor') { @{ Version = $imageVersion; Revision = $revision } } else { @{} }
            Invoke-Step "image $imageName" { Invoke-Image -Root $PSScriptRoot -Name $imageName -Platforms $imagePlatforms -Verify:($Verify -or $imageName -eq 'executor') @stamp | Format-Table -AutoSize | Out-Host }
            $archive = Export-ImageArchive -Root $PSScriptRoot -Name $imageName -Output (Join-Path $imagesOut "$imageName.oci.tar") -Platforms $imagePlatforms @stamp
            Invoke-Step "image scan $imageName" { Invoke-ImageScan -Root $PSScriptRoot -Name $imageName -Bom (Join-Path $imagesOut "$imageName.cdx.json") | Out-Null }
            $definition = Get-ImageDefinition -Root $PSScriptRoot -Name $imageName
            $records += [ordered]@{
                name = $imageName; repository = $(if ($Registry) { "$($Registry.TrimEnd('/'))/$($definition.Published)" } else { $definition.Published }); index = $archive.Index
                platforms = $archive.Platforms; archive = "images/$imageName.oci.tar"; bom = "images/$imageName.cdx.json"; signed = $false
            }
            Write-Host "$imageName image: index $($archive.Index) for $($archive.Platforms.Keys -join ', ')." -ForegroundColor Green
        }
        [System.IO.File]::WriteAllText((Join-Path $releaseRoot 'images.json'), ((ConvertTo-Json -Depth 6 ([ordered]@{ version = $imageVersion; commit = $revision; images = $records })) -replace "`r`n", "`n") + "`n")
        $sandboxIndex = ($records | Where-Object { $_.name -eq 'sandbox' }).index
        $defaults = @(Test-SandboxImageDefaults -Path (Join-Path $PSScriptRoot 'src/Prism.Agents.Sandbox.Container/ContainerSandboxOptions.cs') -Index $sandboxIndex -Registry $Registry)
        if ($defaults.Count -gt 0 -and $imageVersion -notmatch '-') { throw ("A stable release must name its sandbox image in the provider's defaults (build.ps1 sandbox-image-defaults -Registry <registry>, committed before the tag):`n  " + ($defaults -join "`n  ")) }
        foreach ($d in $defaults) { Write-Host "Pre-release: $d (sandbox-image-defaults writes it before a stable release)." -ForegroundColor Yellow }
        Write-Host "Images recorded in build/release/images.json." -ForegroundColor Green
    }
    'sandbox-image-defaults' {
        # The release step that names the published sandbox image in the container provider's defaults (WP-6.7, WP-9.6): the index digest that
        # release-images recorded in images/sandbox/image.lock.json, under -Registry, written into ContainerSandboxOptions.DefaultPythonImage and
        # DefaultJavaScriptImage (static read-only fields: the value is in no public-API line). Run it on the release commit, build, review and commit the result, then tag; the
        # image is reproducible, so the index the pipeline publishes from the tag is this one, which publish-images checks before pushing.
        # With -DryRun, a copy of the two files is written and the change shown, and the source is left as it is.
        if (-not $Registry) { throw 'sandbox-image-defaults needs -Registry, the registry and namespace the release publishes to, such as ghcr.io/example.' }
        $lock = Read-ImageLock -Root $PSScriptRoot -Name sandbox
        if (-not $lock.ContainsKey('index')) { throw 'images/sandbox/image.lock.json records no index: run build.ps1 release-images (or release -Images) first.' }
        $reference = Get-PublishedImageReference -Registry $Registry -Name sandbox -Index $lock.index
        # Not $target: the script's parameter $Target would take the assignment and refuse it.
        $source = Join-Path $PSScriptRoot 'src/Prism.Agents.Sandbox.Container'
        $destination = $source
        if ($DryRun) {
            $destination = Join-Path ([System.IO.Path]::GetTempPath()) "prism-agents-defaults-$([guid]::NewGuid().ToString('N'))"
            New-Item -ItemType Directory -Path $destination | Out-Null
            Copy-Item (Join-Path $source 'ContainerSandboxOptions.cs'), (Join-Path $source 'PublicAPI.Shipped.txt'), (Join-Path $source 'PublicAPI.Unshipped.txt') $destination
        }
        $changes = @(Set-SandboxImageDefaults -Path (Join-Path $destination 'ContainerSandboxOptions.cs') -Reference $reference -Release $Version)
        $changes | ForEach-Object { Write-Host "  $_" }
        $left = @(Test-SandboxImageDefaults -Path (Join-Path $destination 'ContainerSandboxOptions.cs') -Index $lock.index -Registry $Registry)
        if ($left.Count -gt 0) { throw ($left -join "`n") }
        if ($DryRun) { Write-Host "Dry run: written to $destination, the source unchanged." -ForegroundColor Yellow }
        else { Write-Host "$($changes.Count) default(s) now name $reference. Build, review and commit them before tagging the release." -ForegroundColor Green }
    }
    'publish-images' {
        # Publishes the release's images (WP-9.6), from the publish job only: each archive of build/release/images.json copied to
        # <Registry>/<image> at the release's version with its digests kept, and the digest the registry received compared with the index
        # that was built and scanned. First the provider's defaults are checked against the sandbox image's reference at this registry, and
        # the archives against images.json. With -DryRun, everything is checked and the pushes are printed, not made.
        if (-not $Registry -or -not $Version) { throw 'publish-images needs -Registry and -Version.' }
        $releaseImages = @(Read-ReleaseImages -Path (Join-Path $releaseRoot 'images.json'))
        if ($releaseImages.Count -eq 0) { throw 'build/release/images.json records no image: run build.ps1 release-images first.' }
        $plan = @(Get-ImagePublishPlan -Images $releaseImages -Registry $Registry -Version $Version -ReleaseRoot $releaseRoot)
        foreach ($step in $plan) {
            $read = Get-OciArchiveManifests -Path $step.Archive
            if ($read.Index -ne $step.Index) { throw "The archive of $($step.Name) holds $($read.Index), not the recorded $($step.Index)." }
        }
        $sandbox = $plan | Where-Object Name -eq 'sandbox'
        $defaults = @(Test-SandboxImageDefaults -Path (Join-Path $PSScriptRoot 'src/Prism.Agents.Sandbox.Container/ContainerSandboxOptions.cs') -Index $sandbox.Index -Registry $Registry)
        if ($defaults.Count -gt 0 -and $Version -notmatch '-') { throw ("The packages would not name the sandbox image being published:`n  " + ($defaults -join "`n  ")) }
        foreach ($d in $defaults) { Write-Host "Pre-release: $d" -ForegroundColor Yellow }
        foreach ($step in $plan) {
            Write-Host "==> $($step.Name): skopeo $($step.Copy -join ' ')" -ForegroundColor Cyan
            if ($DryRun) { continue }
            Remove-Item $step.DigestFile -ErrorAction SilentlyContinue
            & skopeo @($step.Copy)
            if ($LASTEXITCODE -ne 0) { throw "The push of $($step.Name) failed." }
            $problem = Test-PublishedDigest -DigestFile $step.DigestFile -Index $step.Index
            if ($problem) { throw $problem }
            Write-Host "Published $($step.Reference)." -ForegroundColor Green
        }
        if ($DryRun) { Write-Host "Dry run: $($plan.Count) image(s) checked; nothing pushed." -ForegroundColor Yellow }
    }
    'release-notes' {
        # The release notes from the work packages and the deviations of STATUS.md (WP-9.6), into build/release/release-notes.md.
        Assert-PlanRoot
        $noteVersion = $Version ? $Version : (Select-Xml -Path Directory.Build.props -XPath '//Version').Node.InnerText
        $previous = Get-PreviousRelease -Version $noteVersion -Tags @(git tag --list 'agents-v*')
        $since = if ($previous) { git log -1 --format=%cs "agents-v$previous" } else { $null }
        $notePackages = @(Get-ChildItem $releasePackages -File -Filter 'PrismAI.Agents*.nupkg' -ErrorAction SilentlyContinue | ForEach-Object {
                $identity = Get-PackageIdentity -Path $_.FullName
                [pscustomobject]@{ Id = $identity.Id; Version = $identity.Version; Sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); Signed = (Test-PackageSigned -Path $_.FullName) }
            } | Where-Object Version -eq $noteVersion)
        $noteImages = @(Read-ReleaseImages -Path (Join-Path $releaseRoot 'images.json'))
        $highlightsPath = Join-Path $releaseRoot "notes/$noteVersion.md"
        $highlights = if (Test-Path $highlightsPath) { Get-Content $highlightsPath -Raw } else { $null }
        $notes = New-ReleaseNotes -StatusPath (Join-Path $planRoot 'implementation/STATUS.md') -Version $noteVersion -Commit (git rev-parse --short HEAD) -PreviousVersion $previous -Since $since `
            -Highlights $highlights -Packages $notePackages -Images $noteImages
        New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $releaseRoot 'release-notes.md'), $notes)
        Write-Host 'Release notes written to build/release/release-notes.md'
    }
    'api-ship' {
        # The release step of the API baseline (WP-9.6): every entry of PublicAPI.Unshipped.txt moves to PublicAPI.Shipped.txt, and a *REMOVED*
        # entry takes its member out. Run it on the release commit, build, review and commit the result, then tag.
        $moved = 0
        foreach ($name in Get-ReleaseProjects) {
            $shippedPath = Join-Path $PSScriptRoot "src/$name/PublicAPI.Shipped.txt"; $unshippedPath = Join-Path $PSScriptRoot "src/$name/PublicAPI.Unshipped.txt"
            $unshipped = @(Get-Content $unshippedPath)
            $moved += @(Get-ApiEntries $unshipped).Count
            $next = Get-ShippedApi -Shipped @(Get-Content $shippedPath) -Unshipped $unshipped
            [System.IO.File]::WriteAllText($shippedPath, (($next.Shipped -join "`n") + "`n"))
            [System.IO.File]::WriteAllText($unshippedPath, (($next.Unshipped -join "`n") + "`n"))
        }
        Write-Host "$moved public-API entries moved to PublicAPI.Shipped.txt. Build, review and commit them before tagging the release."
    }
    'release' {
        # The release, end to end and locally as in the pipeline (WP-9.6): the version, the notices, the packages, a second pack that must be
        # byte-identical, the package check, the bills of materials, the vulnerability scan, the signatures (deferred), the release notes and
        # a record of how the artefacts were built. release-check (WP-9.7) runs after it.
        $check = Assert-ReleaseVersion
        $started = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
        Remove-Item (Join-Path $releaseRoot 'artifacts'), (Join-Path $releaseRoot 'reproduce'), (Join-Path $releaseRoot 'images'), (Join-Path $releaseRoot 'images.json') -Recurse -Force -ErrorAction SilentlyContinue
        & $PSCommandPath licences
        Invoke-ReleasePack -Output $releasePackages -ArtifactsPath (Join-Path $releaseRoot 'artifacts/pack') -PackVersion $Version -Baseline $check.Previous
        Write-Host '==> reproducibility: a second pack of the same commit' -ForegroundColor Cyan
        Invoke-ReleasePack -Output (Join-Path $releaseRoot 'reproduce') -ArtifactsPath (Join-Path $releaseRoot 'artifacts/reproduce') -PackVersion $Version -Baseline $check.Previous
        $same = Compare-PackageFolders -First $releasePackages -Second (Join-Path $releaseRoot 'reproduce')
        if ($same.Differences.Count -gt 0) { throw ("Two packs of one commit differ:`n  " + ($same.Differences -join "`n  ")) }
        Write-Host "$($same.Count) packages byte-identical in two packs." -ForegroundColor Green
        & $PSCommandPath package-check
        & $PSCommandPath bom
        & $PSCommandPath vulnerability
        if ($Images) {
            $imageArguments = @{ Version = $Version; Registry = $Registry; Verify = $Verify }
            if ($PSBoundParameters.ContainsKey('Platforms')) { $imageArguments.Platforms = $Platforms }
            & $PSCommandPath release-images @imageArguments
        }
        & $PSCommandPath signatures
        & $PSCommandPath release-notes -Version $Version
        $artifacts = @(Get-ChildItem $releasePackages -File | Where-Object Extension -in '.nupkg', '.snupkg') + @(Get-ChildItem (Join-Path $releaseRoot 'bom') -File -Filter *.json) +
            @(Get-ChildItem (Join-Path $releaseRoot 'images') -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like '*.oci.tar' -or $_.Name -like '*.cdx.json' })
        $builder = if ($env:GITHUB_RUN_ID) { "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID" } else { 'local: products/Prism-Agents/build.ps1 release' }
        $statement = New-ProvenanceStatement -Artifacts @($artifacts.FullName) -Version $Version -Commit (git rev-parse HEAD) -Repository ((git remote get-url origin 2>$null) ?? '') `
            -Builder $builder -Sdk (dotnet --version) -Started $started -Finished ([DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'))
        [System.IO.File]::WriteAllText((Join-Path $releaseRoot 'provenance.intoto.json'), ($statement | ConvertTo-Json -Depth 16) + "`n")
        $dirty = @(git status --porcelain -- . 2>$null).Count
        Write-Host "Release $Version$(if ($check.Previous) { " (after $($check.Previous))" }) built: $($artifacts.Count) artefacts recorded in build/release/provenance.intoto.json." -ForegroundColor Green
        if ($dirty -gt 0) { Write-Host "The working tree has $dirty uncommitted change(s): these packages are not reproducible from a tag." -ForegroundColor Yellow }
    }
    'release-check' {
        # The release criteria that a script can check (WP-9.7; design 13, section 13), over the candidate's test results and build/release/records.
        Assert-PlanRoot
        # The candidate's results: -Results, or the TRX files the test targets wrote to TestResults/candidate.
        $candidate = if ($Results) { $Results } else { Join-Path $PSScriptRoot 'TestResults/candidate' }
        $failures = @(Invoke-ReleaseCheck -Root $PSScriptRoot -PlanRoot $planRoot -Configuration $Configuration -Results $candidate)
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
