# The checks of a release (WP-4.12) beyond the gates ci-pr and ci-nightly run: every P0 requirement has a row in the
# traceability matrix naming a test that exists (TraceabilityTests), and every relative link of the specifications,
# the root documents and docs/ resolves.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$repository = Split-Path -Parent $Context.SolutionRoot

Write-Step 'Checking the traceability of the P0 requirements'
$project = Join-Path $Context.SolutionRoot 'tests/PrismRag.ArchitectureTests/PrismRag.ArchitectureTests.csproj'
Invoke-Tool dotnet build $project --configuration $Context.Configuration
Invoke-Tool dotnet test --project $project --no-build --configuration $Context.Configuration --filter-class '*TraceabilityTests'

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
