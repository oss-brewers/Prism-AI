# The checks of a release (WP-4.12) beyond the gates ci-pr and ci-nightly run: every P0 requirement has a row in the
# traceability matrix naming a test that exists (TraceabilityTests); each exit criterion of release R2 (product document
# 05, section 4.3; WP-5.14) has the tests that demonstrate it, which the gates run; and every relative link of the
# specifications, the root documents and docs/ resolves.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$repository = Split-Path -Parent $Context.SolutionRoot

Write-Step 'Checking the traceability of the P0 requirements'
$project = Join-Path $Context.SolutionRoot 'tests/PrismRag.ArchitectureTests/PrismRag.ArchitectureTests.csproj'
Invoke-Tool dotnet build $project --configuration $Context.Configuration
Invoke-Tool dotnet test --project $project --no-build --configuration $Context.Configuration --filter-class '*TraceabilityTests'

Write-Step 'Checking the tests of the R2 exit criteria'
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
    Write-Host 'Exit criteria without their tests:'
    $missing | ForEach-Object { Write-Host "  $_" }
    throw "$(@($missing).Count) R2 exit criterion check(s) failed."
}

Write-Host "Each of the $($criteria.Count) R2 exit criteria has its tests, and each of the $($templates.Count) templates three golden documents."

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
    $broken | ForEach-Object { Write-Host "  $_" }
    throw "$(@($broken).Count) documentation link(s) are broken."
}

Write-Host "Every link of $($documents.Count) documents resolves."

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
    $open | ForEach-Object { Write-Host "  $_" }
    throw "$(@($open).Count) R4 exit criterion check(s) failed."
}

Write-Host "Each of the $($r4.Count) R4 exit criteria has its tests."
