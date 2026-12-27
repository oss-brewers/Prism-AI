# The checks of a release (WP-4.12) beyond the gates ci-pr and ci-nightly run: every requirement of release 1.0 has a
# row in the traceability matrix naming a test that exists, and every NFR a test or a gate (TraceabilityTests); each exit
# criterion of release 1.0 (R1, R2 and R3 together: product document 06, sections 4.1 to 4.4; WP-4.12, WP-5.14, WP-9.12),
# R4 (WP-8.11) and R5 (WP-10.7) has the tests that demonstrate it, which the gates run; and every relative link of the
# specifications, the root documents and docs/ resolves. Every check runs, and the target fails at the end with all
# that is missing.
#
# Some criteria are not tests: a defect count, an independent penetration test, a 72-hour soak on the scale profile. The
# release manager attests them in PRISM_RAG_RELEASE_ATTESTATIONS, a list of criterion ids separated by commas (the
# release pipeline reads it from the repository variable RELEASE_ATTESTATIONS); an unattested one fails the check.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$failures = [System.Collections.Generic.List[string]]::new()

$repository = Split-Path -Parent $Context.SolutionRoot

Write-Step 'Checking the traceability of the requirements of release 1.0'
$project = Join-Path $Context.SolutionRoot 'tests/PrismRag.ArchitectureTests/PrismRag.ArchitectureTests.csproj'
Invoke-Tool dotnet build $project --configuration $Context.Configuration
Invoke-Tool dotnet test --project $project --no-build --configuration $Context.Configuration --filter-class '*TraceabilityTests'

Write-Step 'Checking the tests of the R2 exit criteria (release 1.0)'
# Each criterion, and the test classes that demonstrate it. ci-pr runs the unit, component, conformance and integration
# tiers, ci-nightly the end-to-end and browser tiers and the layout quality gate; here they must exist.
$criteria = [ordered]@{
    'E2-1 Journey J2 passes end to end'                              = @('JourneyJ2Tests')
    'E2-2 NFR-QUAL-007 and NFR-PERF-011 on the parser golden set'     = @('LayoutAnalyzerGoldenTests', 'LayoutThroughputBench')
    'E2-3 Every template has golden tests on three documents'        = @('TemplateGoldenTests')
    'E2-4 Parser crash isolation demonstrated by fault injection'    = @('WorkerSurvivesParserCrashTests')
    'E2-5 A second search store passes conformance and end to end'  = @('QdrantSearchIndexConformance', 'EndToEndOnQdrantTests', 'ComposeStandardSmokeTests')
}
$sources = Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'tests') -Recurse -Filter '*.cs' |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
    ForEach-Object { [System.IO.File]::ReadAllText($_.FullName) }
$missing = foreach ($criterion in $criteria.Keys) {
    foreach ($class in $criteria[$criterion]) {
        if (-not ($sources | Where-Object { $_ -match "\bclass\s+$class\b" })) { "${criterion}: no test class $class" }
    }
}

# E2-3: the golden chunk files of each built-in template, at least three documents each.
$templates = 'general', 'one', 'qa', 'table', 'manual', 'paper', 'book', 'laws', 'presentation', 'picture', 'audio', 'email'
$golden = Join-Path $Context.SolutionRoot 'tests/PrismRag.Plugins.Chunking.Tests/Fixtures/Templates'
$missing += foreach ($template in $templates) {
    $folder = Join-Path $golden $template
    $files = if (Test-Path -LiteralPath $folder) { @(Get-ChildItem -LiteralPath $folder -Filter '*.chunks.json') } else { @() }
    if ($files.Count -lt 3) { "E2-3: the template $template has $($files.Count) golden document(s), not three" }
}

if ($missing) {
    Write-Host 'R2 exit criteria without their tests:'
    $missing | ForEach-Object { Write-Host "  $_"; $failures.Add("R2 $_") }
}
else {
    Write-Host "Each of the $($criteria.Count) R2 exit criteria has its tests, and each of the $($templates.Count) templates three golden documents."
}

Write-Step 'Checking the documentation links'
$documents = @(
    Get-ChildItem -LiteralPath (Join-Path $repository 'product'), (Join-Path $repository 'design'), (Join-Path $repository 'implementation') -Recurse -Filter '*.md'
    Get-ChildItem -LiteralPath $repository -Filter '*.md'
    Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'docs') -Recurse -Filter '*.md'
    Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'deploy') -Recurse -Filter '*.md'
)
$broken = foreach ($document in $documents) {
    $text = [System.IO.File]::ReadAllText($document.FullName)
    foreach ($link in [regex]::Matches($text, '\]\((?!https?:|mailto:|#)([^)#\s]+)')) {
        if (-not (Test-Path -LiteralPath (Join-Path $document.DirectoryName $link.Groups[1].Value))) { "$($document.FullName): $($link.Groups[1].Value)" }
    }
}

if ($broken) {
    Write-Host 'Links that resolve to nothing:'
    $broken | ForEach-Object { Write-Host "  $_"; $failures.Add("Link $_") }
}
else {
    Write-Host "Every link of $($documents.Count) documents resolves."
}

Write-Step 'Checking the criteria of every release, of R1 and of R3 (release 1.0)'
# Product document 06, sections 4.1 (E0, every release), 4.2 (E1, R1) and 4.4 (E3, R3; WP-9.12); R1, R2 and R3 ship
# together as release 1.0, so their criteria are checked together, E2 in the section above. A criterion is shown by test
# classes (C# classes under tests/, or TypeScript test files under src/Clients), by a file of the source tree, or by the release
# manager's attestation. The gates that run the tests are ci-pr, ci-nightly and the release tier (test-release).
$webTests = @(Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'src/Clients') -Recurse -Filter '*.test.ts*' |
    Where-Object { $_.FullName -notmatch '[\\/]node_modules[\\/]' } | ForEach-Object { $_.Name -replace '\.test\.tsx?$', '' })
$r3 = [ordered]@{
    'E0-1 Every in-scope requirement has a passing acceptance test in the matrix' = @{ Tests = @('TraceabilityTests') }
    'E0-2 The coverage gates pass on the release commit'                         = @{ Files = @('build/coverage-thresholds.json', 'build/targets/coverage-gate.ps1') }
    'E0-3 Conformance suites pass for every shipped plugin'                       = @{ Files = @('build/targets/test-conformance.ps1') }
    'E0-4 Architecture tests pass with zero violations'                           = @{ Files = @('tests/PrismRag.ArchitectureTests/PrismRag.ArchitectureTests.csproj') }
    'E0-5 No open critical or high defect; medium defects triaged'                = @{ Attested = $true }
    'E0-6 Scans show no unmitigated high or critical finding; SBOM published'     = @{ Tests = @('ImageTests'); Files = @('build/targets/scan.ps1', 'build/targets/images.ps1') }
    'E0-7 Upgrade from the previous release tested with suspended runs'           = @{ Tests = @('UpgradeTests', 'SchemaGuardTests', 'CheckpointEnvelopeCompatibilityTests') }
    'E0-8 Documentation of every feature and configuration option is published'   = @{ Tests = @('OptionsDocumentationTests', 'NodeReferenceDocTests'); Files = @('docs/reference/options.md', 'build/targets/docs-build.ps1') }
    'E0-9 The isolation suite reports zero cross-workspace access'                = @{ Tests = @('IsolationSuiteTests') }
    'E1-1 Journey J1 passes end to end on the minimal profile'                    = @{ Tests = @('JourneyJ1Tests') }
    'E1-2 A first-time tester completes J1 in 15 minutes from the quick start'    = @{ Files = @('docs/quickstart.md'); Attested = $true }
    'E1-3 NFR-PERF-001, 002 and 010 met on a 100,000-chunk corpus'                = @{ Tests = @('RetrievalLatencyBench', 'ChatOverheadBench', 'IngestionThroughputBench'); Attested = $true }
    'E1-4 NFR-QUAL-001, 003 and 004 met on the MVP evaluation subset'             = @{ Tests = @('EvaluationRunnerTests'); Files = @('tests/eval/suites/mvp.json'); Attested = $true }
    'E1-5 Re-parse atomicity demonstrated under continuous query load'           = @{ Tests = @('ReparseUnderLoadTests') }
    'E3-1 Journeys J3, J4, J7 and J8 pass end to end'                             = @{ Tests = @('JourneyJ3Tests', 'JourneyJ4Tests', 'JourneyJ7Tests', 'JourneyJ8Tests') }
    'E3-2 Every NFR target is met on the reference corpus and hardware'           = @{ Files = @('tests/PrismRag.LoadTests'); Attested = $true }
    'E3-3 Durable run recovery shown by killing hosts in the chaos suite'         = @{ Tests = @('DurableRunChaosTests') }
    'E3-4 Sandbox escape, SSRF, XSS and prompt-injection test sets pass'          = @{ Tests = @('SandboxEscapeTests', 'SsrfToolSetTests', 'SsrfConnectorSetTests', 'MarkdownView', 'PromptInjectionBaselineTests', 'PromptInjectionToolTests') }
    'E3-5 Independent penetration test with no open high or critical finding'     = @{ Attested = $true }
    'E3-6 The accessibility audit passes WCAG 2.2 AA on the top 20 screens'       = @{ Tests = @('AccessibilityAuditTests') }
    'E3-7 The scale profile deployed from repository assets, soaked for 72 hours' = @{ Tests = @('KubernetesAssetsTests'); Attested = $true }
    'E3-8 The mutation-score gate is met'                                         = @{ Files = @('build/targets/mutation.ps1') }
    'E3-9 Every shipped agent template runs green in the regression suite'        = @{ Tests = @('TemplateRegressionTests') }
    'R3 The restore drill reproduces retrieval (FR-ADM-010)'                      = @{ Tests = @('RestoreDrillTests'); Files = @('deploy/backup/prismrag-backup.sh', 'deploy/backup/compose.backup.yaml') }
}
$attested = @(($env:PRISM_RAG_RELEASE_ATTESTATIONS ?? '') -split '[,\s]+' | Where-Object { $_ })
$r3Missing = foreach ($criterion in $r3.Keys) {
    $id = ($criterion -split ' ')[0]
    $shown = $r3[$criterion]
    foreach ($class in @($shown['Tests'] | Where-Object { $_ })) {
        if (-not ($sources | Where-Object { $_ -match "\bclass\s+$class\b" }) -and $class -notin $webTests) { "${criterion}: no test $class" }
    }
    foreach ($file in @($shown['Files'] | Where-Object { $_ })) {
        if (-not (Test-Path -LiteralPath (Join-Path $Context.SolutionRoot $file))) { "${criterion}: no $file" }
    }
    if ($shown['Attested'] -and $id -notin $attested) { "${criterion}: not attested in PRISM_RAG_RELEASE_ATTESTATIONS" }
}

if ($r3Missing) {
    Write-Host 'Criteria of release 1.0 (every release, R1 and R3) not yet shown:'
    $r3Missing | ForEach-Object { Write-Host "  $_"; $failures.Add($_) }
}
else {
    Write-Host "Each of the $($r3.Count) criteria of release 1.0 (every release, R1 and R3) is shown."
}

Write-Step 'Checking the quarantined tests (NFR-MNT-010)'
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
    $overdue | ForEach-Object { Write-Host "  $_"; $failures.Add("NFR-MNT-010 $_") }
}
else {
    Write-Host "$(@($quarantined).Count) test(s) quarantined, none for more than five working days."
}

Write-Step 'Checking the tests of the R4 exit criteria'
# Each criterion of release R4 (product document 06, section 4.5; WP-8.11), and the test classes that demonstrate it.
# The evaluations of E4-2 and of E4-3's groundedness need a real model's answers and wait on decision D16 (todo.md): until
# they are written the check names them, and R4 cannot be released.
$r4 = [ordered]@{
    'E4-1 Journeys J5 and J6 pass end to end'                                           = @('JourneyJ5Tests', 'JourneyJ6Tests')
    'E4-2 NFR-QUAL-009, the agentic gain on the multi-hop subset'                      = @('AgenticEvaluation')
    'E4-3 The compilation templates are structurally valid and grounded'               = @('TreeCompilerConformance', 'PageIndexCompilerConformance', 'MindMapCompilerConformance', 'CompilerGroundednessEval')
    'E4-4 Tier-1 connectors and first-party channels pass their conformance suites'    = @('S3CompatibleConformance', 'AzureBlobConformance', 'GoogleCloudStorageConformance', 'WebDavConformance', 'SitemapConformance', 'RssConformance', 'RestApiConformance', 'OneDriveConformance', 'GoogleDriveConformance', 'ConfluenceConformance', 'NotionConformance', 'GitHubConformance', 'TeamsConformance', 'SlackConformance', 'DiscordConformance', 'TelegramConformance', 'WhatsAppConformance', 'SyncJobHandlerTests', 'PruneJobHandlerTests')
    'E4-5 Dataset-level compilation does not delay document availability (FR-KC-020)' = @('DocumentAvailabilityTests')
}
$open = foreach ($criterion in $r4.Keys) {
    foreach ($class in $r4[$criterion]) {
        if (-not ($sources | Where-Object { $_ -match "\bclass\s+$class\b" })) { "${criterion}: no test class $class" }
    }
}

if ($open) {
    Write-Host 'R4 exit criteria without their tests:'
    $open | ForEach-Object { Write-Host "  $_"; $failures.Add("R4 $_") }
}
else {
    Write-Host "Each of the $($r4.Count) R4 exit criteria has its tests."
}

Write-Step 'Checking the R5 exit criteria'
# Product document 06, section 4.6 (WP-10.7). E5-1 needs the full-scale runs of the scale suite on a dedicated environment
# (WP-10.4), which a machine of the pipeline cannot hold; E5-3 needs the evidence pack assembled on the release commit
# (./build.ps1 evidence-pack, with Docker). The release manager attests both.
$r5 = [ordered]@{
    'E5-1 NFR-SCALE-003 and 005 demonstrated at full scale'                 = @{ Tests = @('ScaleSearchScenario', 'ScaleTenancyScenario'); Files = @('docs/operate/scale-validation.md', 'build/targets/test-scale.ps1'); Attested = $true }
    'E5-2 The migration toolkit imports the fixture deployment and passes' = @{ Tests = @('MigrationAcceptanceTests') }
    'E5-3 The compliance evidence pack is assembled on the release commit' = @{ Tests = @('EvidencePackBuildTests', 'DataFlowInventoryTests', 'ComplianceScenarioTests', 'EgressInventoryTests'); Files = @('docs/compliance/controls-mapping.md', 'build/targets/evidence-pack.ps1'); Attested = $true }
}
$r5Missing = foreach ($criterion in $r5.Keys) {
    $id = ($criterion -split ' ')[0]
    $shown = $r5[$criterion]
    foreach ($class in @($shown['Tests'] | Where-Object { $_ })) {
        if (-not ($sources | Where-Object { $_ -match "\bclass\s+$class\b" })) { "${criterion}: no test $class" }
    }
    foreach ($file in @($shown['Files'] | Where-Object { $_ })) {
        if (-not (Test-Path -LiteralPath (Join-Path $Context.SolutionRoot $file))) { "${criterion}: no $file" }
    }
    if ($shown['Attested'] -and $id -notin $attested) { "${criterion}: not attested in PRISM_RAG_RELEASE_ATTESTATIONS" }
}

if ($r5Missing) {
    Write-Host 'R5 exit criteria not yet shown:'
    $r5Missing | ForEach-Object { Write-Host "  $_"; $failures.Add("R5 $_") }
}
else {
    Write-Host "Each of the $($r5.Count) R5 exit criteria is shown."
}

if ($failures.Count -gt 0) {
    throw "$($failures.Count) release check(s) failed; they are listed above."
}
