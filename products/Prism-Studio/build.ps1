#!/usr/bin/env pwsh
<#
.SYNOPSIS
    The build of Prism AI Studio (design/Prism-Studio/implementation/00-solution-structure-and-bootstrap.md, section 4).

.DESCRIPTION
    ./build.ps1                      lists every target and the work package that brings it
    ./build.ps1 feeds                fills build/feeds from Prism Gateway, Prism AI Workflow and Prism-Agents in this repository
    ./build.ps1 restore; build; verify; test-unit
    ./build.ps1 test-unit -Project Prism.Studio.Canvas.Tests
    ./build.ps1 test-component -NoBuild      runs what the last build produced (after ./build.ps1 build); refused when a source has changed since
    ./build.ps1 coverage; coverage-gate      merges every tier's report whose binaries were built from the sources as they are, however old
    ./build.ps1 format -Fix
    ./build.ps1 images [-Registry ghcr.io/oss-brewers -Tag 1.0.0]     the images prism-studio and prism-studio-migrator
    ./build.ps1 test-deployment              the profiles' Compose files and manifests against the images (after ./build.ps1 images)
    ./build.ps1 test-load                    the performance requirements against the Standard profile (after ./build.ps1 images)
    ./build.ps1 docs [-Fix]                  the documents against the product; -Fix writes their generated parts
    ./build.ps1 release-check [-Quick] [-Records <folder>]
                                             the release criteria (T12.7): every gate and tier, the records, the matrix, STATUS, the pre-release
                                             rule, the versions and baselines. A step that passed at this commit from a clean tree (the ledger,
                                             TestResults/ledger) is not run again; -Quick runs no step and reports each without such a pass.
                                             -Records names the suites' evidence (TestResults/records by default)
    ./build.ps1 sbom; sign                   the software bill of materials; the signing of artifacts/packages and the images (unsigned without a key)
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)] [string] $Target = 'list',
    [string] $Project,
    [string] $Configuration = 'Debug',
    [switch] $Fix,
    [switch] $NoBuild,
    # The images' repository and tag (./build.ps1 images): prism-studio/prism-studio:dev by default; a release passes ghcr.io/oss-brewers and its version.
    [string] $Registry = 'prism-studio',
    [string] $Tag = 'dev',
    # release-check: report each step from the ledger and run none; and the folder of the suites' evidence.
    [switch] $Quick,
    [string] $Records
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$solution = 'Prism.Studio.slnx'
$framework = 'net11.0'

# Every target, what it does, and the work package that brings it (document 00, section 4). A target whose work package has not arrived
# says so, instead of failing on something missing.
$targets = [ordered]@{
    'restore'              = @{ Does = 'NuGet restore of the solution, from the three local feeds and the public feed'; From = 'T0.1'; Ready = $true }
    'feeds'                = @{ Does = 'Fill build/feeds from the components in this repository (build/feeds.ps1)'; From = 'T0.1'; Ready = $true }
    'build'                = @{ Does = 'Build with warnings as errors'; From = 'T0.1'; Ready = $true }
    'format'               = @{ Does = 'dotnet format, checking (or with -Fix, fixing)'; From = 'T0.1'; Ready = $true }
    'verify'               = @{ Does = 'format, build and the dependency checks together'; From = 'T0.1'; Ready = $true }
    'test-unit'            = @{ Does = 'Unit tests: every test class without another tier'; From = 'T0.1'; Ready = $true }
    'test-component'       = @{ Does = 'Tests of the tier Component: a module with its store, on PostgreSQL in a container'; From = 'T0.6'; Ready = $true }
    'test-runtime'         = @{ Does = 'Tests of the tier Runtime: plans built into definitions and run'; From = 'T2.2'; Ready = $true }
    'test-contract'        = @{ Does = 'Tests of the tier Contract: each plane binding against the real component'; From = 'T1.7'; Ready = $true }
    'test-without-context' = @{ Does = 'The unit, component and runtime tiers with the context plane absent'; From = 'T1.7'; Ready = $true }
    'test-e2e'             = @{ Does = 'Tests of the tier E2E: the whole host, with a scripted model'; From = 'T3.6'; Ready = $true }
    'test-security'        = @{ Does = 'Tests of the tier Security: isolation, plane identity, secrets, hostile content'; From = 'T1.5'; Ready = $true }
    'test-web'             = @{ Does = "The web client's tests (Vitest, with coverage)"; From = 'T13.1'; Ready = $true }
    'web-lint'             = @{ Does = "The web client's lint and type check"; From = 'T13.1'; Ready = $true }
    'web-build'            = @{ Does = "The web client's build, its size budgets and the production bundle's check"; From = 'T13.1'; Ready = $true }
    'test-browser'         = @{ Does = 'Browser journeys: against the mock server, the timed canvas against the optimised build, and against the end-to-end host when STUDIO_E2E_HOST is set'; From = 'T13.13'; Ready = $true }
    'test-load'            = @{ Does = 'The performance requirements: the tier Load against the Standard profile (after ./build.ps1 images) and the timed canvas in the browser'; From = 'T12.5'; Ready = $true }
    'arch'                 = @{ Does = 'The architecture tests'; From = 'T0.3'; Ready = $true }
    'openapi-check'        = @{ Does = 'The generated OpenAPI description against the committed one'; From = 'T3.5'; Ready = $true }
    'docs'                 = @{ Does = 'The documents under docs/ against the product (DocsBuildTests, ErrorMessageReviewTests); with -Fix, write their generated parts'; From = 'T12.6'; Ready = $true }
    'coverage'             = @{ Does = "Merge the tiers' coverage reports whose measured binaries were built from the current sources"; From = 'T0.2'; Ready = $true }
    'coverage-gate'        = @{ Does = 'Apply build/coverage-thresholds.json to the merged coverage'; From = 'T0.2'; Ready = $true }
    'mutation'             = @{ Does = 'Mutation testing of Canvas and Runtime'; From = 'T0.2'; Ready = $false }
    'scan'                 = @{ Does = 'Vulnerable packages, licences against build/licences.allow.json, secrets'; From = 'T0.2'; Ready = $true }
    'notices'              = @{ Does = 'Write THIRD-PARTY-NOTICES.txt from the resolved graph'; From = 'T0.2'; Ready = $true }
    'deps-check'           = @{ Does = 'No pre-release package outside build/prerelease.allow.txt'; From = 'T0.2'; Ready = $true }
    'build-tests'          = @{ Does = 'The tests of build.ps1 and its gates (tests/build, Pester 3)'; From = 'T0.1'; Ready = $true }
    'status'               = @{ Does = 'Check the plan and regenerate its matrix (tools/prism-studio-plan.py at the repository root)'; From = 'T0.2'; Ready = $true }
    'migrate'              = @{ Does = "Apply every component's migrations, then Studio's, to a database"; From = 'T0.4'; Ready = $true }
    'pack'                 = @{ Does = 'Pack the packages into artifacts/packages and check them against build/packages.txt (PackageSetTests)'; From = 'T12.1'; Ready = $true }
    'images'               = @{ Does = 'Build the images prism-studio (the host, the web client, the components) and prism-studio-migrator, reproducibly'; From = 'T12.4'; Ready = $true }
    'test-deployment'      = @{ Does = "Tests of the tier Deployment: each profile's Compose file or manifests against the built images"; From = 'T12.4'; Ready = $true }
    'sbom'                 = @{ Does = 'Write the software bill of materials (CycloneDX) of the packages and the client into artifacts/sbom'; From = 'T12.7'; Ready = $true }
    'sign'                 = @{ Does = 'Sign artifacts/packages and the images when a key is configured; otherwise report each unsigned'; From = 'T12.7'; Ready = $true }
    'release-check'        = @{ Does = 'The release criteria: every gate and tier, the records, the matrix, STATUS, pre-releases, versions, baselines'; From = 'T12.7'; Ready = $true }
}

# The test tiers other than Unit, as values of the trait Category (document 00, section 4).
$tiers = 'Component', 'Runtime', 'Contract', 'E2E', 'Security', 'Load', 'Deployment'

function Invoke-Step([string] $Name, [scriptblock] $Body) {
    Write-Host "==> $Name"
    # A step that runs no native command must not inherit the exit code of an earlier one (a test project without tests of a tier exits 8).
    $global:LASTEXITCODE = 0
    & $Body
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$Name failed (exit code $LASTEXITCODE)." }
}

function Get-TestProjects {
    if ($Project) { return @($Project) }
    Get-ChildItem tests -Directory | Where-Object {
        $file = Join-Path $_.FullName "$($_.Name).csproj"
        (Test-Path $file) -and -not (Select-String -Path $file -Pattern '<PrismStudioReceiving>true</PrismStudioReceiving>', '<IsTestProject>false</IsTestProject>' -Quiet)
    } | ForEach-Object Name
}

function Get-TestExecutable([string] $Name) { Join-Path "tests/$Name/bin/$Configuration/$framework" ($IsWindows ? "$Name.exe" : $Name) }

# Runs test projects' executables with a filter on the trait Category. Exit code 8 means the project has no test of the tier. The tier is
# also in PRISM_STUDIO_TIER, for a fixture that a filter does not reach: the contract tier's host starts only for that tier.
# The tests are built once per run of this script: the solution (one walk of the project graph, not one per test project), or the one project
# that -Project names. -NoBuild skips it, for a run after ./build.ps1 build.
$script:testsBuilt = $NoBuild.IsPresent
function Build-Tests {
    if ($script:testsBuilt) { return }
    if ($Project) {
        if (-not (Test-Path "tests/$Project/$Project.csproj")) { throw "There is no test project tests/$Project." }
        Invoke-Step "build $Project" { dotnet build "tests/$Project" -c $Configuration -v q --nologo | Out-Host }
    }
    else { Invoke-Step 'build' { dotnet build $solution -c $Configuration -v q --nologo | Out-Host } }
    $script:testsBuilt = $true
}

# With -NoBuild, the binaries must have been built from the sources as they are: a run over binaries older than a change would report
# coverage of lines that have since moved (Gates.psm1, Assert-CurrentBinaries, by the checksums of the sources each PDB names). Checked once.
$script:binariesChecked = -not $NoBuild.IsPresent
function Assert-TestBinaries([string[]] $TestProjects) {
    if ($script:binariesChecked) { return }
    $built = @($TestProjects | Where-Object { Test-Path (Get-TestExecutable $_) })
    if ($built.Count -gt 0) { Invoke-Step 'binaries against the sources' { Assert-CurrentBinaries -Root $PSScriptRoot -TestProjects $built -Configuration $Configuration -Framework $framework } }
    $script:binariesChecked = $true
}

function Invoke-Tests([string[]] $Arguments, [string] $Label) {
    $failed = @()
    Build-Tests
    $testProjects = @(Get-TestProjects)
    Assert-TestBinaries $testProjects
    $assemblies = Get-ProductAssemblies -Root $PSScriptRoot
    $env:PRISM_STUDIO_TIER = $Label
    try {
        foreach ($testProject in $testProjects) {
            if (-not (Test-Path "tests/$testProject/$testProject.csproj")) { throw "There is no test project tests/$testProject." }
            if (-not (Test-Path (Get-TestExecutable $testProject))) { throw "tests/$testProject is not built: run ./build.ps1 build, or leave out -NoBuild." }
            Write-Host "--- $testProject ($Label)"
            $results = Join-Path $PSScriptRoot "TestResults/$Label"
            $report = Join-Path $results "$testProject.$Label.cobertura.xml"
            # The sources of the binaries this run loads, read before it, are recorded beside its report for the merge (Write-CoverageSources).
            # An earlier run's report and record go first, so that a run that writes no report leaves none behind to be merged.
            $binaries = Get-RunBinaries -Root $PSScriptRoot -TestProject $testProject -Assemblies $assemblies -Configuration $Configuration -Framework $framework
            Remove-Item -LiteralPath $report, (Get-CoverageSourcesPath $report) -ErrorAction SilentlyContinue
            & (Get-TestExecutable $testProject) @Arguments --progress off --results-directory $results --coverage --coverage-output-format cobertura --coverage-output "$testProject.$Label.cobertura.xml"
            $exitCode = $LASTEXITCODE
            if (Test-Path -LiteralPath $report) {
                Write-CoverageSources -Report $report -TestProject $testProject -Binaries $binaries -Assemblies $assemblies
            }
            if ($exitCode -eq 8) { Write-Host "    no test of this tier in $testProject" }
            elseif ($exitCode -ne 0) { $failed += $testProject }
        }
    }
    finally { Remove-Item Env:PRISM_STUDIO_TIER -ErrorAction SilentlyContinue }
    if ($failed.Count -gt 0) { throw "Tests failed in: $($failed -join ', ')" }
    # Every project passed or had no test of the tier (exit code 8): the script must not end with that 8, which a pipeline step reads as a failure.
    $global:LASTEXITCODE = 0
}

# Prism.Studio.Client's Generated/ from openapi/v1.json (T12.1), by the Kiota of .config/dotnet-tools.json. Without -Fix, a difference fails.
function Assert-GeneratedClient([switch] $Fix) {
    $committed = Join-Path $PSScriptRoot 'src/Clients/Prism.Studio.Client/Generated'
    $output = if ($Fix) { $committed } else { Join-Path ([System.IO.Path]::GetTempPath()) "prism-studio-client-$PID" }
    dotnet tool restore | Out-Null
    dotnet tool run kiota generate -l CSharp -d (Join-Path $PSScriptRoot 'openapi/v1.json') -c StudioApiClient -n Prism.Studio.Client.Generated -o $output `
        --exclude-backward-compatible --clean-output --log-level Error | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Kiota failed.' }
    Remove-Item (Join-Path $output 'kiota-lock.json') -ErrorAction SilentlyContinue
    if ($Fix) { return }
    try {
        $relative = { param($root) Get-ChildItem $root -Recurse -File | ForEach-Object { [System.IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/') } | Sort-Object }
        $left = & $relative $committed; $right = & $relative $output
        $differ = @(Compare-Object $left $right | ForEach-Object InputObject)
        foreach ($file in ($left | Where-Object { $right -contains $_ })) {
            # Compared as text with LF line ends: Git keeps the committed copy with LF, and Kiota writes the platform's.
            if ((Get-Content -Raw (Join-Path $committed $file)).Replace("`r`n", "`n") -ne (Get-Content -Raw (Join-Path $output $file)).Replace("`r`n", "`n")) { $differ += $file }
        }
        if ($differ.Count -gt 0) { throw "The generated client is stale ($($differ.Count) files, such as $($differ[0])): ./build.ps1 openapi-check -Fix writes it." }
    }
    finally { Remove-Item $output -Recurse -Force -ErrorAction SilentlyContinue }
}

function Invoke-Tier([string] $Tier) { Invoke-Tests @('--filter-trait', "Category=$Tier") $Tier.ToLowerInvariant() }

# The web client's npm scripts (L10, section 15), installed from the lock file when node_modules is missing.
function Invoke-Web([string[]] $Scripts) {
    Push-Location (Join-Path $PSScriptRoot 'src/Web')
    try {
        if (-not (Test-Path node_modules)) { Invoke-Step 'npm ci' { npm ci --no-audit --no-fund | Out-Host } }
        foreach ($script in $Scripts) { Invoke-Step "npm run $script" { npm run $script | Out-Host } }
    }
    finally { Pop-Location }
}

# The images of L11, section 7.1 (T12.4). Each is published into artifacts/images/<image>/app (Release, deterministic, without an apphost, the
# commit recorded), with the licence, the notice and the generated third-party notices in licenses/, then built from that folder alone, its
# files' times set to the commit's (SOURCE_DATE_EPOCH), so that one commit gives the same layers wherever it is built.
function Build-Images {
    $revision = (git rev-parse HEAD 2>$null) ?? ''
    $epoch = (git log -1 --format=%ct 2>$null) ?? '0'
    # By XPath: most property groups have no Version, and enumerating the property over them throws under a caller's strict mode (deploy.ps1).
    $version = [string](([xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version')?.InnerText)
    Invoke-Web 'build'
    $stage = Join-Path $PSScriptRoot 'artifacts/images'
    $notices = Join-Path ([System.IO.Path]::GetTempPath()) "prism-studio-notices-$PID.txt"
    Invoke-Step 'notices' { Write-Notices -Root $PSScriptRoot -Solution $solution -Path $notices }
    try {
        foreach ($image in @(
                @{ Name = 'prism-studio'; Project = 'hosts/Prism.Studio.Host/Prism.Studio.Host.csproj'; Extra = @('-p:PrismStudioContext=true') },
                @{ Name = 'prism-studio-migrator'; Project = 'hosts/Prism.Studio.Migrator/Prism.Studio.Migrator.csproj'; Extra = @() })) {
            $root = Join-Path $stage $image.Name
            if (Test-Path $root) { Remove-Item $root -Recurse -Force }
            $app = Join-Path $root 'app'
            Invoke-Step "publish $($image.Name)" {
                dotnet publish $image.Project -c Release -o $app --nologo -v q -nodeReuse:false -p:ContinuousIntegrationBuild=true -p:UseAppHost=false `
                    -p:SourceRevisionId=$revision -p:GenerateDocumentationFile=false @($image.Extra) | Out-Host
            }
            $licences = New-Item -ItemType Directory -Force (Join-Path $root 'licenses')
            Copy-Item (Join-Path $PSScriptRoot '../../LICENSE'), (Join-Path $PSScriptRoot 'NOTICE') $licences
            Copy-Item $notices (Join-Path $licences 'THIRD-PARTY-NOTICES.txt')
            if ($image.Name -eq 'prism-studio' -and -not (Test-Path (Join-Path $app 'web/index.html'))) { throw "The published host holds no web client (web/index.html)." }
            # Every staged file takes the commit's time, so that the layers' bytes do not depend on when the build ran; BuildKit takes the same
            # time for the image's own dates from SOURCE_DATE_EPOCH. The context is a copy in a folder of this build's own: BuildKit sends a folder
            # it has seen before by difference, and a file of the same size and time (an assembly whose size its sections' alignment kept, under
            # the commit's time) would not be sent again, leaving the image with the older one (found by T12.5's performance suite).
            $when = [DateTimeOffset]::FromUnixTimeSeconds([long]$epoch).UtcDateTime
            $context = Join-Path ([System.IO.Path]::GetTempPath()) "prism-studio-image-$($image.Name)-$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
            Copy-Item $root $context -Recurse
            Get-ChildItem $root, $context -Recurse -Force | ForEach-Object { $_.LastWriteTimeUtc = $when }
            # Not $name: Invoke-Step's own $Name would shadow it inside the step.
            $reference = "$Registry/$($image.Name):$Tag"
            try {
                Invoke-Step "image $reference" {
                    docker buildx build -f (Join-Path $PSScriptRoot "images/$($image.Name)/Dockerfile") --build-arg "VERSION=$version" --build-arg "SOURCE_REVISION=$revision" `
                        --build-arg "SOURCE_DATE_EPOCH=$epoch" --provenance=false --load -t $reference $context | Out-Host
                }
            }
            finally { Remove-Item $context -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    finally { Remove-Item $notices -ErrorAction SilentlyContinue }
}

function Invoke-UnitTests {
    $exclude = $tiers | ForEach-Object { '--filter-not-trait'; "Category=$_" }
    Invoke-Tests $exclude 'unit'
}

if ($Target -eq 'list') {
    Write-Host 'Targets of ./build.ps1 (document 00, section 4):'
    foreach ($entry in $targets.GetEnumerator()) {
        $mark = $entry.Value.Ready ? '   ' : ' * '
        Write-Host ("{0}{1,-22} {2} ({3})" -f $mark, $entry.Key, $entry.Value.Does, $entry.Value.From)
    }
    Write-Host ' * arrives with the work package named beside it'
    return
}

if (-not $targets.Contains($Target)) { throw "Unknown target '$Target'. ./build.ps1 lists the targets." }
if (-not $targets[$Target].Ready) { throw "The target '$Target' is not yet available: it arrives with $($targets[$Target].From) (design/Prism-Studio/implementation/STATUS.md)." }

Import-Module (Join-Path $PSScriptRoot 'build/scripts/Gates.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'build/scripts/Release.psm1') -Force

# Every target's outcome goes to the ledger (TestResults/ledger/<target>.json) with the commit, which release-check reads. A run limited to one
# project is not the target's whole run, and is not recorded.
$ledgerTarget = ($Project -or $Target -eq 'release-check') ? $null : $Target
$clock = [System.Diagnostics.Stopwatch]::StartNew()
trap {
    if ($ledgerTarget) { Write-LedgerEntry -Root $PSScriptRoot -Target $ledgerTarget -Passed $false -Seconds $clock.Elapsed.TotalSeconds }
    break
}

switch ($Target) {
    'feeds' { Invoke-Step 'feeds' { & (Join-Path $PSScriptRoot 'build/feeds.ps1') } }
    'restore' {
        $source = ([xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.PrismComponentsSource | Where-Object { $_ } | Select-Object -First 1
        if ($source -eq 'local' -and -not (Test-Path build/feeds/agents)) { throw 'build/feeds is empty: run ./build.ps1 feeds first.' }
        Invoke-Step 'restore' { dotnet restore $solution --nologo -v q }
    }
    'build' { Invoke-Step 'build' { dotnet build $solution -c $Configuration --nologo -v q -warnaserror } }
    'format' {
        $check = $Fix ? @() : @('--verify-no-changes')
        Invoke-Step 'format' { dotnet format $solution @check --no-restore -v q }
    }
    'verify' {
        Invoke-Step 'format' { dotnet format $solution --verify-no-changes --no-restore -v q }
        Invoke-Step 'build' { dotnet build $solution -c $Configuration --nologo -v q -warnaserror }
        Invoke-Step 'deps-check' { Assert-PrereleaseRule -Root $PSScriptRoot -Solution $solution }
    }
    'test-unit' { Invoke-UnitTests }
    'test-component' { Invoke-Tier 'Component' }
    'test-runtime' { Invoke-Tier 'Runtime' }
    'test-contract' { Invoke-Tier 'Contract' }
    'test-e2e' { Invoke-Tier 'E2E' }
    'test-security' { Invoke-Tier 'Security' }
    'test-deployment' {
        # The profiles against the images ./build.ps1 images made (PRISM_STUDIO_IMAGE_PREFIX and PRISM_STUDIO_VERSION name others).
        $env:PRISM_STUDIO_IMAGE_PREFIX ??= $Registry
        $env:PRISM_STUDIO_VERSION ??= $Tag
        $Project = 'Prism.Studio.E2E.Tests'
        Invoke-Tier 'Deployment'
    }
    'images' { Build-Images }
    'test-without-context' {
        # Every tier but Contract and E2E, with the context plane absent (STU-PLT-4): the tests read PRISM_STUDIO_CONTEXT and, when it is
        # 'absent', register no context package and assert that none is loaded.
        $env:PRISM_STUDIO_CONTEXT = 'absent'
        try {
            Invoke-UnitTests
            Invoke-Tier 'Component'
            Invoke-Tier 'Runtime'
        }
        finally { Remove-Item Env:PRISM_STUDIO_CONTEXT -ErrorAction SilentlyContinue }
    }
    'test-load' {
        # The tier Load (T12.5, PerformanceSuite and the benchmarks of T3.4, T5.5 and T6.5): the suite runs against the Standard profile with a
        # simulated model, on the images ./build.ps1 images made (PRISM_STUDIO_IMAGE_PREFIX and PRISM_STUDIO_VERSION name others); a budget set for
        # the reference environment is asserted with PRISM_STUDIO_REFERENCE_ENV=1. Then STU-PERF-1 in the browser: the timed canvas journey
        # against the optimised build. Each suite writes its evidence under TestResults/records (PRISM_STUDIO_RECORDS).
        $env:PRISM_STUDIO_IMAGE_PREFIX ??= $Registry
        $env:PRISM_STUDIO_VERSION ??= $Tag
        Invoke-Tier 'Load'
        Push-Location (Join-Path $PSScriptRoot 'src/Web')
        try {
            if (-not (Test-Path node_modules)) { Invoke-Step 'npm ci' { npm ci --no-audit --no-fund | Out-Host } }
            Invoke-Step 'playwright install chromium' { npx playwright install chromium | Out-Host }
            Invoke-Step 'CanvasScaleJourney (STU-PERF-1)' { npx playwright test --project perf --no-deps | Out-Host }
        }
        finally { Pop-Location }
    }
    'test-web' { Invoke-Web 'test' }
    'web-lint' { Invoke-Web 'lint' }
    'web-build' { Invoke-Web 'build' }
    'test-browser' {
        # Playwright's Chromium for the version the client pins; a machine that has it already downloads nothing.
        Push-Location (Join-Path $PSScriptRoot 'src/Web')
        try { Invoke-Step 'playwright install chromium' { npx playwright install chromium | Out-Host } } finally { Pop-Location }
        Invoke-Web 'e2e'
    }
    'arch' {
        $Project = 'Prism.Studio.ArchitectureTests'
        Invoke-Tests @() 'arch'
    }
    'openapi-check' {
        # The committed description against the generated one, and against version 1.0.0's (T12.7: no breaking difference, ApiBaselineTests).
        $Project = 'Prism.Studio.Server.Tests'
        Invoke-Tests @('--filter-class', '*ApiDescriptionTests', '--filter-class', '*ApiBaselineTests') 'openapi'
        # The .NET client is generated from the committed description by Kiota (T12.1): regenerated here and compared, or with -Fix written.
        Invoke-Step 'client' { Assert-GeneratedClient -Fix:$Fix }
    }
    'docs' {
        # The reference under docs/ is written from the product (T12.6): DocsBuildTests fail while a committed copy is stale, and with -Fix write it.
        # The same tests run in test-unit, so a stale document fails the pipeline too.
        $Project = 'Prism.Studio.Docs.Tests'
        if ($Fix) { $env:PRISM_STUDIO_UPDATE_DOCS = '1' }
        try { Invoke-Tests @() 'docs' }
        finally { Remove-Item Env:PRISM_STUDIO_UPDATE_DOCS -ErrorAction SilentlyContinue }
    }
    'coverage' { Invoke-Step 'coverage' { Merge-Coverage -Root $PSScriptRoot } }
    'coverage-gate' { Invoke-Step 'coverage-gate' { Assert-CoverageGate -Root $PSScriptRoot } }
    'scan' {
        Invoke-Step 'vulnerable packages' { Assert-NoVulnerablePackage -Solution $solution }
        Invoke-Step 'licences' { Assert-LicenceRule -Root $PSScriptRoot -Solution $solution }
        Invoke-Step 'npm licences' { Assert-NpmLicenceRule -Root $PSScriptRoot }
        Invoke-Step 'secrets' { Assert-NoSecret -Root $PSScriptRoot }
    }
    'notices' { Invoke-Step 'notices' { Write-Notices -Root $PSScriptRoot -Solution $solution } }
    'deps-check' { Invoke-Step 'deps-check' { Assert-PrereleaseRule -Root $PSScriptRoot -Solution $solution } }
    'status' {
        $tool = Join-Path $PSScriptRoot '../../tools/prism-studio-plan.py'
        if (-not (Test-Path $tool)) { throw "The plan's tool is not at ${tool}: status runs in the Prism-AI monorepo." }
        Invoke-Step 'status' { python $tool --check }
    }
    'build-tests' {
        if (-not (Get-Module -ListAvailable Pester | Where-Object { $_.Version -eq [version]'3.4.0' })) {
            Install-Module Pester -RequiredVersion 3.4.0 -Scope CurrentUser -Force -SkipPublisherCheck -AllowClobber
        }
        Import-Module Pester -RequiredVersion 3.4.0 -Force
        $result = Invoke-Pester (Join-Path $PSScriptRoot 'tests/build') -PassThru -Quiet
        Write-Host "$($result.PassedCount) passed, $($result.FailedCount) failed"
        if ($result.FailedCount -gt 0) { throw "$($result.FailedCount) build test(s) failed." }
        # Some build tests run a native command that is meant to fail: its exit code must not become the target's.
        $global:LASTEXITCODE = 0
    }
    'migrate' {
        Invoke-Step 'migrate' { dotnet run --project hosts/Prism.Studio.Migrator -c $Configuration --nologo -- migrate --all }
    }
    'sbom' { Invoke-Step 'sbom' { Write-Sbom -Root $PSScriptRoot -Solution $solution | Out-Null } }
    'sign' {
        # The images of this version, when ./build.ps1 images made them (-Registry and -Tag name them); the packages of ./build.ps1 pack.
        $images = @('prism-studio', 'prism-studio-migrator') | ForEach-Object { "$Registry/${_}:$Tag" } | Where-Object { (Get-Command docker -ErrorAction SilentlyContinue) -and $(docker image inspect $_ *> $null; $LASTEXITCODE -eq 0) }
        Invoke-Step 'sign' { Invoke-ReleaseSigning -Root $PSScriptRoot -Images @($images) }
    }
    'release-check' {
        # T12.7: every gate of document 00, section 5, every tier, the suites' records, the matrix, STATUS, the pre-release rule, the versions, the
        # baselines and the signing key. Each step runs in a process of its own (./build.ps1 <target>), unless the ledger shows it passed at this
        # commit; with -Quick none runs. Every gap is listed, of every kind, and any gap fails the target.
        $repository = Join-Path $PSScriptRoot '../..'
        $buildScript = Join-Path $PSScriptRoot 'build.ps1'
        $configuration = $Configuration
        $runner = { param([string] $Step) & pwsh -NoProfile -File $buildScript $Step -Configuration $configuration | Out-Host; $LASTEXITCODE -eq 0 }.GetNewClosure()
        $notReady = @($targets.GetEnumerator() | Where-Object { -not $_.Value.Ready } | ForEach-Object Key)
        $gapArguments = @{
            Root     = $PSScriptRoot
            Design   = (Join-Path $repository 'design/Prism-Studio')
            Tool     = (Join-Path $repository 'tools/prism-studio-plan.py')
            NotReady = $notReady
            Packages = @(Get-ResolvedPackages -Solution $solution)
            Quick    = $Quick
            Runner   = $runner
        }
        if ($Records) { $gapArguments.Records = (Resolve-Path $Records).Path }
        $gaps = @(Get-ReleaseGaps @gapArguments)
        Write-ReleaseGaps $gaps
        if ($gaps.Count -gt 0) { throw "The release check found $($gaps.Count) gap(s)." }
    }
    'pack' {
        # Every packable project (Directory.Build.props, PrismStudioPackages; the command line as a .NET tool), then PackageSetTests over what
        # was made: the set equals build/packages.txt, the names are PrismAI.Studio.* over Prism.Studio.* assemblies, and no package depends on a
        # module.
        $packages = Join-Path $PSScriptRoot 'artifacts/packages'
        if (Test-Path $packages) { Remove-Item $packages -Recurse -Force }
        # Each project of src/ and hosts/ is packed on its own: a pack of the solution file packs only the projects whose own file sets IsPackable,
        # and these take it from Directory.Build.props. A project that is not packable makes nothing.
        $projects = Get-ChildItem src, hosts -Recurse -Filter *.csproj | Where-Object {
            $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' -and -not (Select-String -Path $_.FullName -Pattern '<PrismStudioReceiving>true</PrismStudioReceiving>' -Quiet)
        }
        foreach ($packed in $projects) {
            # Deterministic, with the commit recorded (T12.7: the packages built reproducibly).
            Invoke-Step "pack $($packed.BaseName)" { dotnet pack $packed.FullName -c $Configuration -o $packages --nologo -v q -p:ContinuousIntegrationBuild=true | Out-Host }
        }
        Invoke-Step 'package times' { Set-PackageTimes -Folder $packages -Time ([DateTimeOffset]::FromUnixTimeSeconds([long]((git log -1 --format=%ct 2>$null) ?? '0'))) }
        $env:PRISM_STUDIO_PACKAGES = $packages
        try {
            $Project = 'Prism.Studio.ArchitectureTests'
            Invoke-Tests @('--filter-class', '*PackageSetTests') 'pack'
        }
        finally { Remove-Item Env:PRISM_STUDIO_PACKAGES -ErrorAction SilentlyContinue }
    }
}
if ($ledgerTarget) { Write-LedgerEntry -Root $PSScriptRoot -Target $ledgerTarget -Passed $true -Seconds $clock.Elapsed.TotalSeconds }
