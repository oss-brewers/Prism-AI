# The compliance evidence pack (WP-10.7; C7.6 for the context layer), assembled under artifacts/evidence-pack/<commit> from
# the release commit: the controls mapping with the result of every test it links, the data-flow inventory (declared from
# the code, and what a journey observed), the security test reports, the scans, the penetration-test brief and state, the
# threat-model review, an index and a manifest with the SHA-256 of every file. It needs Docker (the Integration and
# Security tiers run on PostgreSQL in containers, scan-history runs Gitleaks) and the network the scans use.
#
# It collects what exists and says in its index what it cannot show. The platform's audit sample and its verification
# left with its accounts and audit log: Prism-RAG writes its audit records to the host's sink (IKnowledgeAuditSink),
# whose own evidence covers them. The deletion check's reports are not written by a test yet. A file whose writing test
# was skipped (the checks of the controls mapping and the data-flow inventory are, until C7.6 restores them against the
# context layer's requirements) is a part the pack cannot show. It fails when the working tree differs from the commit,
# when a test it runs fails, when a writing test ran and its file is missing, or when a scan fails; the pack stays on
# disk either way, with what failed and what it cannot show in its index.
#
# PRISM_RAG_PENTEST_REPORT may name the report of an independent penetration test; it is copied into the pack. Without
# it the pack says that the test has not been performed.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/EvidencePack.psm1') -Force

# The files the pack's tests write (EvidencePackBuildTests checks this list against the tests that write them).
$expectedFiles = @(
    'controls/linked-tests.json'
    'data-flow/data-flow-inventory.json'
    'data-flow/data-flow-inventory.md'
    'data-flow/egress-observed.json'
)
# The test class that writes each of them, and its project.
$writers = [ordered]@{
    'controls/linked-tests.json'         = 'EvidencePackBuildTests'
    'data-flow/data-flow-inventory.json' = 'DataFlowInventoryTests'
    'data-flow/data-flow-inventory.md'   = 'DataFlowInventoryTests'
    'data-flow/egress-observed.json'     = 'EgressInventoryTests'
}

$failures = [System.Collections.Generic.List[string]]::new()
$notShown = [System.Collections.Generic.List[string]]::new()
$solution = $Context.SolutionRoot
$repository = Split-Path -Parent $solution

Write-Step 'Reading the release commit'
$commit = (& git -C $repository rev-parse HEAD).Trim()
$describe = (& git -C $repository describe --tags --always --dirty).Trim()
$changed = @(& git -C $repository status --porcelain --untracked-files=no)
if ($changed.Count -gt 0) {
    throw "The working tree differs from the commit $commit in $($changed.Count) tracked file(s); the pack is built from a commit. Commit or stash first."
}
$created = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
$release = @{ Commit = $commit; Describe = $describe; Created = $created }
$pack = Join-Path $Context.ArtifactsRoot "evidence-pack/$($commit.Substring(0, 12))"
if (Test-Path -LiteralPath $pack) { Remove-Item -LiteralPath $pack -Recurse -Force }
foreach ($folder in 'controls', 'data-flow', 'security', 'test-results') {
    New-Item -ItemType Directory -Force -Path (Join-Path $pack $folder) | Out-Null
}
Write-Host "Commit $commit ($describe); the pack goes to $pack."

Write-Step 'Building the solution'
Invoke-Tool dotnet build $Context.Solution --no-restore -warnaserror --nologo --configuration $Context.Configuration

$previous = $env:PRISM_RAG_EVIDENCE_DIR
$env:PRISM_RAG_EVIDENCE_DIR = $pack
$writersRun = @('PrismRag.Security.Tests.EgressInventoryTests')
try {
    Write-Step 'Checking the links of the controls mapping and generating the data-flow inventory'
    $deployment = Resolve-TestProject $Context 'PrismRag.Deployment.Tests'
    & dotnet test --project $deployment --no-build --configuration $Context.Configuration --filter-class '*EvidencePackBuildTests' --filter-class '*DataFlowInventoryTests' `
        --results-directory (Join-Path $pack 'test-results/PrismRag.Deployment.Tests') --report-trx --report-trx-filename 'links.trx'
    if ($LASTEXITCODE -ne 0) { $failures.Add('EvidencePackBuildTests or DataFlowInventoryTests failed: a link of the controls mapping or the data-flow inventory is broken') }

    Write-Step 'Observing what a journey reaches (EgressInventoryTests)'
    & dotnet test --project (Resolve-TestProject $Context 'PrismRag.Security.Tests') --no-build --configuration $Context.Configuration --filter-class '*EgressInventoryTests' `
        --results-directory (Join-Path $pack 'test-results/PrismRag.Security.Tests') --report-trx --report-trx-filename 'egress.trx'
    if ($LASTEXITCODE -ne 0) { $failures.Add("EgressInventoryTests failed (exit code $LASTEXITCODE): the journey reached an endpoint the deployment did not configure, or did not run") }

    $linksPath = Join-Path $pack 'controls/linked-tests.json'
    $links = if (Test-Path -LiteralPath $linksPath) { @([System.IO.File]::ReadAllText($linksPath) | ConvertFrom-Json) } else { @() }
    $groups = @(Group-LinkedTest -Links $links)
    Write-Host "$($links.Count) linked test(s) in $($groups.Count) project(s)."

    foreach ($group in $groups) {
        $run = @($group.Run | Where-Object { $_ -notin $writersRun })
        if ($run.Count -eq 0) { continue }
        Write-Step "Running the linked tests of $($group.Project) ($($run.Count) class(es))"
        $filters = @($run | ForEach-Object { '--filter-class'; $_ })
        & dotnet test --project (Resolve-TestProject $Context $group.Project) --no-build --configuration $Context.Configuration @filters `
            --results-directory (Join-Path $pack "test-results/$($group.Project)") --report-trx --report-trx-filename "$($group.Project).trx"
        if ($LASTEXITCODE -ne 0) { $failures.Add("Linked tests of $($group.Project) failed (exit code $LASTEXITCODE)") }
    }
}
finally {
    $env:PRISM_RAG_EVIDENCE_DIR = $previous
}

Write-Step 'Reading the test reports'
$results = @(Get-ChildItem -LiteralPath (Join-Path $pack 'test-results') -Recurse -Filter '*.trx' | ForEach-Object { Read-TrxResult -Path $_.FullName })
$byClass = Measure-ClassResult -Results $results
$passed = @($results | Where-Object Outcome -EQ 'Passed').Count
$failed = @($results | Where-Object Outcome -EQ 'Failed').Count
$notRun = $results.Count - $passed - $failed
Write-Host "$($results.Count) test(s): $passed passed, $failed failed, $notRun not run."
$missingResults = @($links | Where-Object { -not $byClass.ContainsKey($_.class) -and @(@($_.categories) | Where-Object { $_ -in 'Unit', 'Component', 'Integration', 'Security', 'Conformance' }).Count -gt 0 } | ForEach-Object { "$($_.control) $($_.class)" })
foreach ($missing in $missingResults) { $failures.Add("No result for the linked test $missing") }
[System.IO.File]::WriteAllText((Join-Path $pack 'controls/results.md'), "# Results of the linked tests`n`nCommit ``$commit```n`n" + (Format-ControlResult -Links $links -ByClass $byClass))

# A document of the guides copied into the pack; one that is not there is a part the pack cannot show.
function Copy-PackDocument([string]$Source, [string]$Destination, [string]$What) {
    $path = Join-Path $solution $Source
    if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination (Join-Path $pack $Destination) }
    else { $notShown.Add("${What}: $Source is not in the tree.") }
}

Copy-PackDocument 'docs/compliance/controls-mapping.md' 'controls/controls-mapping.md' 'Controls mapping'

Write-Step 'Running the scans'
foreach ($scan in 'scan', 'scan-history') {
    $log = Join-Path $pack "security/$scan.txt"
    & pwsh -NoProfile -File (Join-Path $solution 'build.ps1') $scan *> $log
    if ($LASTEXITCODE -ne 0) { $failures.Add("The target $scan failed; see security/$scan.txt") }
    Write-Host "$scan`: exit code $LASTEXITCODE, output in security/$scan.txt"
}
$sboms = Join-Path $Context.ArtifactsRoot 'images/sbom'
if (Test-Path -LiteralPath $sboms) {
    Copy-Item -LiteralPath $sboms -Destination (Join-Path $pack 'security/sbom') -Recurse
}
else {
    $notShown.Add('Bills of materials of the images: ./build.ps1 images has not made them on this machine (artifacts/images/sbom); attach those of the release pipeline.')
}

Write-Step 'Adding the penetration test and the threat-model review'
Copy-PackDocument 'docs/operate/penetration-test.md' 'security/penetration-test-brief.md' 'Penetration-test brief'
Copy-PackDocument 'docs/architecture/threat-model-review.md' 'security/threat-model-review.md' 'Threat-model review'
$penetration = if ($env:PRISM_RAG_PENTEST_REPORT -and (Test-Path -LiteralPath $env:PRISM_RAG_PENTEST_REPORT)) {
    Copy-Item -LiteralPath $env:PRISM_RAG_PENTEST_REPORT -Destination (Join-Path $pack "security/penetration-test-report$([System.IO.Path]::GetExtension($env:PRISM_RAG_PENTEST_REPORT))")
    'The report of the independent penetration test is in this folder.'
}
else {
    'Not performed. No independent penetration test of this release has been made. The brief for one is penetration-test-brief.md.'
}
[System.IO.File]::WriteAllText((Join-Path $pack 'security/penetration-test-status.md'), "# Penetration test`n`n$penetration`n")

Write-Step 'Checking the files of the pack'
foreach ($state in Get-PackFileState -Pack $pack -Writers $writers -ByClass $byClass) {
    switch ($state.State) {
        'missing' { $failures.Add("The pack has no $($state.File), although $($state.Writer) ran") }
        'skipped' { $notShown.Add("$($state.File): $($state.Writer), which writes it, did not run (its tests are skipped until C7.6 restores them against the context layer's requirements, or it has no result).") }
    }
}
$notShown.Add('Audit sample and its hash-chain verification: Prism-RAG writes its audit records to the host''s sink (IKnowledgeAuditSink); in the suite''s host that is Prism-Agents'' audit store, whose own evidence covers the chain. The platform''s audit log and the scripted scenario that sampled it left with its accounts.')
$notShown.Add('Retention and deletion: no test writes the deletion check''s reports (GET /rag/v1/admin/deletion-check) for a document, a dataset, an end user''s memory and a tenant yet.')
$notShown.Add("Penetration test: $penetration")

$elsewhere = @($groups | ForEach-Object { $_.Elsewhere } | Where-Object { $_ })
$index = @(
    '# Compliance evidence pack'
    ''
    "Commit ``$commit`` ($describe), assembled $created by ``./build.ps1 evidence-pack``. How to read it: docs/compliance/evidence-pack.md."
    ''
    '| Part | Files |'
    '|---|---|'
    '| Controls mapping and the result of every linked test | `controls/controls-mapping.md`, `controls/results.md`, `controls/linked-tests.json` |'
    '| Data-flow inventory: declared from the code, and observed on a journey | `data-flow/data-flow-inventory.md`, `data-flow/data-flow-inventory.json`, `data-flow/egress-observed.json` |'
    '| Security: test reports, scans, penetration test, threat-model review | `test-results/`, `security/` |'
    '| Manifest: every file with its SHA-256 | `manifest.json` |'
    ''
    "Linked tests: $($links.Count); test results: $($results.Count), $passed passed, $failed failed, $notRun not run."
    ''
    '## Not shown by this pack'
    ''
    $notShown | ForEach-Object { "- $_" }
    if ($elsewhere.Count -gt 0) { "- Linked tests of tiers the pack does not run (run by their own gates): $(@($elsewhere | ForEach-Object { "``$($_.Class)`` ($($_.Target))" }) -join ', ')." }
    ''
    '## Failures'
    ''
    if ($failures.Count -eq 0) { 'None.' } else { $failures | ForEach-Object { "- $_" } }
)
[System.IO.File]::WriteAllText((Join-Path $pack 'README.md'), ($index -join "`n") + "`n")
[System.IO.File]::WriteAllText((Join-Path $pack 'manifest.json'), (New-EvidenceManifest -Folder $pack -Release $release))

Write-Host ''
Write-Host 'What the pack cannot show:'
$notShown | ForEach-Object { Write-Host "  - $_" }

if ($failures.Count -gt 0) {
    Write-Host ''
    Write-Host 'The evidence pack failed:'
    $failures | ForEach-Object { Write-Host "  - $_" }
    throw "$($failures.Count) part(s) of the evidence pack failed; the pack at $pack says which."
}

$global:LASTEXITCODE = 0
Write-Host "The evidence pack is in $pack; its index lists the $($notShown.Count) part(s) it cannot show."
