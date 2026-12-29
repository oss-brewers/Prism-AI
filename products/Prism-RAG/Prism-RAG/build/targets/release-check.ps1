# The checks of a release of Prism-RAG, the context layer (C7.6), beyond the gates ci-pr, ci-nightly and the release tier
# run: every Must requirement of the requirements (products/Prism-RAG/design/product/requirements) has a row in the
# traceability matrix (design/implementation/09-traceability-matrix.md) whose proving tests exist; each release criterion
# of version 1.0 (the requirements, section 12) and the release's own requirements (RAG-PLT-10, RAG-SEC-7) are shown by
# tests that exist, which the gates run, by files of the tree, or by the release manager's attestation; no shipped project
# resolves a pre-release package; no test is quarantined for too long; and every relative link of the design, the
# product's root documents, docs/ and deploy/ resolves. Every check runs, and the target fails at the end with all that is
# missing. It builds nothing and runs no test: that the tests pass is for the gates that run them.
#
# Some criteria are not tests: the evaluation measures recorded for each strategy, the Minimal profile started from the
# published assets, the description and the clients published, a security review of what is new. The release manager
# attests them in PRISM_RAG_RELEASE_ATTESTATIONS, a list of criterion ids separated by commas (the release pipeline reads
# it from the repository variable RELEASE_ATTESTATIONS); an unattested one fails the check.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/ReleaseCheck.psm1') -Force

$failures = [System.Collections.Generic.List[string]]::new()

# products/Prism-RAG: the solution's folder, the design beside it, and the product's root documents.
$repository = Split-Path -Parent $Context.SolutionRoot
$design = Join-Path $repository 'design'
$classes = @(Get-TestClassName -SolutionRoot $Context.SolutionRoot)
$projects = @(Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'tests') -Directory | ForEach-Object Name)

Write-Step 'Checking the traceability of the Must requirements'
$requirementsPath = Join-Path $design 'product/requirements/System-requirements.md'
$matrixPath = Join-Path $design 'implementation/09-traceability-matrix.md'
$traced = foreach ($path in $requirementsPath, $matrixPath) {
    if (-not (Test-Path -LiteralPath $path)) { "no $path" }
}
if (-not $traced) {
    $priorities = Get-RequirementPriority -Text ([System.IO.File]::ReadAllText($requirementsPath))
    $rows = Get-TraceabilityRow -Text ([System.IO.File]::ReadAllText($matrixPath))
    $must = @($priorities.Keys | Where-Object { $priorities[$_] -eq 'Must' })
    $traced = @(Test-Traceability -Priorities $priorities -Rows $rows -Classes $classes -Projects $projects)
    if ($must.Count -eq 0) { $traced += "no Must requirement read from $requirementsPath" }
}

if ($traced) {
    Write-Host 'Must requirements whose proof the matrix or the test tree lacks:'
    $traced | ForEach-Object { Write-Host "  $_"; $failures.Add("Traceability $_") }
}
else {
    Write-Host "Each of the $($must.Count) Must requirements has a row in the matrix, and every test class and project it names exists."
}

Write-Step 'Checking the release criteria of version 1.0'
# The requirements, section 12 (criteria 1 to 7), and the release's own requirements (RAG-PLT-10, RAG-SEC-7; C7.6). A
# criterion is shown by test classes (C# classes under tests/, or TypeScript test files under src/Clients), by files of
# the tree (relative to the solution), or by the release manager's attestation. The gates that run the tests are ci-pr,
# ci-nightly (with test-eval), test-parity, test-security and the release tier (test-release).
$criteria = [ordered]@{
    'RC-1 Every Must requirement is met and traced to a test'                     = @{ Files = @('../design/implementation/09-traceability-matrix.md', 'build/coverage-thresholds.json', 'build/targets/coverage-gate.ps1', 'build/targets/test-conformance.ps1') }
    'RC-2 The parity tests of RAG-ORG-3 and RAG-ORG-4 pass'                       = @{ Tests = @('BuiltInPipelineParityTests', 'RetrievalRankingParityTests', 'AnswerServiceCitationParityTests', 'MetadataEnricherParityTests'); Files = @('tests/PrismRag.Parity.Tests/PrismRag.Parity.Tests.csproj', 'build/targets/test-parity.ps1') }
    'RC-3 The evaluation gates pass for hybrid; graph, corrective, agentic measured' = @{ Tests = @('EvaluationRunnerTests'); Files = @('tests/eval/baseline.json', 'build/targets/test-eval.ps1'); Attested = $true }
    'RC-4 The architecture tests of RAG-PLT-1 and RAG-PLT-2 pass'                 = @{ Tests = @('TargetRulesTests', 'CarveOutTests', 'ModelUseTests', 'ModuleBoundaryTests', 'PreviewDependencyTests'); Files = @('tests/PrismRag.ArchitectureTests/PrismRag.ArchitectureTests.csproj', 'build/targets/arch.ps1') }
    'RC-5 The isolation suite passes on prism_rag, the search store and the blob store' = @{ Tests = @('IsolationSuiteTests', 'AclIsolationSuite', 'McpIsolationTests', 'AccessOnEveryPathTests'); Files = @('build/targets/test-security.ps1') }
    'RC-6 The Minimal profile starts from published assets with PostgreSQL and a model endpoint' = @{ Tests = @('MinimalProfileTests'); Files = @('deploy/compose/minimal/compose.yaml'); Attested = $true }
    'RC-7 The OpenAPI description is published, and the three clients are generated from it' = @{ Tests = @('ApiCompatibilityTests', 'ClientContractTests', 'GeneratedClientSmokeTests'); Files = @('openapi/v1.json', 'src/Clients/PrismRag.Client', 'src/Clients/prismrag-client-ts', 'src/Clients/prismrag-client-python', 'build/targets/python-client.ps1', 'build/targets/openapi-check.ps1'); Attested = $true }
    'PLT-10 Apache License 2.0, and every mandatory dependency permissively licensed' = @{ Files = @('../LICENSE', 'build/permitted-licences.txt', 'build/targets/scan.ps1', 'build/targets/notices.ps1', 'THIRD-PARTY-NOTICES.md') }
    'SEC-7 Releases are signed and ship with a bill of materials'                 = @{ Tests = @('ImageTests'); Files = @('build/targets/images.ps1', 'build/targets/pack.ps1') }
    'REVIEW A security review of templates, skills and their uploads, function invocation, the answer route, tokens and keys' = @{ Attested = $true }
}
$attested = @(($env:PRISM_RAG_RELEASE_ATTESTATIONS ?? '') -split '[,\s]+' | Where-Object { $_ })
$classSet = [System.Collections.Generic.HashSet[string]]::new([string[]]$classes, [System.StringComparer]::Ordinal)
$notShown = foreach ($criterion in $criteria.Keys) {
    $id = ($criterion -split ' ')[0]
    $shown = $criteria[$criterion]
    foreach ($class in @($shown['Tests'] | Where-Object { $_ })) {
        if (-not $classSet.Contains($class)) { "${criterion}: no test $class" }
    }
    foreach ($file in @($shown['Files'] | Where-Object { $_ })) {
        if (-not (Test-Path -LiteralPath (Join-Path $Context.SolutionRoot $file))) { "${criterion}: no $file" }
    }
    if ($shown['Attested'] -and $id -notin $attested) { "${criterion}: not attested in PRISM_RAG_RELEASE_ATTESTATIONS" }
}

if ($notShown) {
    Write-Host 'Release criteria of version 1.0 not yet shown:'
    $notShown | ForEach-Object { Write-Host "  $_"; $failures.Add($_) }
}
else {
    Write-Host "Each of the $($criteria.Count) release criteria of version 1.0 is shown."
}

Write-Step 'Checking for pre-release dependencies'
# What the shipped projects (src/) resolve, from their lock files; the projects without one (the AOT-compatible ones)
# take their versions from Directory.Packages.props like the rest. An optional adapter listed in build/PreviewAdapters.txt
# may resolve a preview (ADR-019); it is named, and does not fail the check.
$allowed = @(Get-Content -LiteralPath (Join-Path $Context.SolutionRoot 'build/PreviewAdapters.txt') | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
$lockFiles = @(Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'src') -Recurse -Filter 'packages.lock.json' -File |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' } | ForEach-Object FullName)
$previews = @(Get-PreReleaseDependency -LockFiles $lockFiles -AllowedProjects $allowed)
$refused = @($previews | Where-Object { -not $_.Allowed } | Group-Object Package, Version | ForEach-Object {
        $first = $_.Group[0]
        "$($first.Package) $($first.Version), resolved by $(@($_.Group.Project | Sort-Object -Unique) -join ', ')"
    })
foreach ($preview in $previews | Where-Object Allowed | Sort-Object Project, Package -Unique) {
    Write-Host "  Allowed: $($preview.Project), an optional adapter, resolves $($preview.Package) $($preview.Version)."
}

if ($refused) {
    Write-Host 'Pre-release packages the shipped projects resolve:'
    $refused | ForEach-Object { Write-Host "  $_"; $failures.Add("Pre-release $_") }
}
else {
    Write-Host "No shipped project of the $($lockFiles.Count) with a lock file resolves a pre-release package outside the listed adapters."
}

Write-Step 'Checking the documentation links'
$folders = @($design, (Join-Path $Context.SolutionRoot 'docs'), (Join-Path $Context.SolutionRoot 'deploy')) | Where-Object { Test-Path -LiteralPath $_ }
$documents = @(
    $folders | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -Filter '*.md' -File | Where-Object { $_.FullName -notmatch '[\\/]node_modules[\\/]' } }
    Get-ChildItem -LiteralPath $repository -Filter '*.md' -File
)
$broken = @(Find-BrokenLink -Documents $documents)

if ($broken) {
    Write-Host 'Links that resolve to nothing:'
    $broken | ForEach-Object { Write-Host "  $_"; $failures.Add("Link $_") }
}
else {
    Write-Host "Every link of $($documents.Count) documents resolves."
}

Write-Step 'Checking the quarantined tests'
# A flaky test is skipped with the reason "Quarantined yyyy-MM-dd D-Rn-nn: why" (QuarantineTests checks the form) and
# is fixed or removed within five working days: a release does not ship with one quarantined longer.
$today = [DateOnly]::FromDateTime([DateTime]::Today)
$quarantined = @(
    Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'tests') -Recurse -Filter '*.cs'
    Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'src/Clients') -Recurse -Filter '*.test.ts*'
) | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' -and $_.Name -ne 'QuarantineTests.cs' } | ForEach-Object {
    $file = $_.FullName
    foreach ($match in [regex]::Matches([System.IO.File]::ReadAllText($file), 'Quarantined (\d{4}-\d{2}-\d{2}) (D-R\d+-\d{2})')) {
        [pscustomobject]@{ File = $file; Day = [DateOnly]::ParseExact($match.Groups[1].Value, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture); Defect = $match.Groups[2].Value }
    }
}
$overdue = foreach ($test in $quarantined) {
    $working = 0
    for ($day = $test.Day.AddDays(1); $day -le $today; $day = $day.AddDays(1)) {
        if ($day.DayOfWeek -notin [DayOfWeek]::Saturday, [DayOfWeek]::Sunday) { $working++ }
    }
    if ($working -gt 5) { "$($test.File): quarantined on $($test.Day) under $($test.Defect), $working working days ago" }
}

if ($overdue) {
    Write-Host 'Tests quarantined for more than five working days:'
    $overdue | ForEach-Object { Write-Host "  $_"; $failures.Add("Quarantine $_") }
}
else {
    Write-Host "$(@($quarantined).Count) test(s) quarantined, none for more than five working days."
}

if ($failures.Count -gt 0) {
    throw "$($failures.Count) release check(s) failed; they are listed above."
}
