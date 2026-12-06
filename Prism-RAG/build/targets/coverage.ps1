# Merges every coverage report under artifacts/test (the .NET tiers and the web workspaces) into one
# Cobertura file, an HTML report and a summary, all under artifacts/coverage. The same line covered by two
# test projects counts once.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Merging coverage reports'

$testResults = Join-Path $Context.ArtifactsRoot 'test'
$target = Join-Path $Context.ArtifactsRoot 'coverage'

$reports = @()
if (Test-Path -LiteralPath $testResults) {
    $reports = @(Get-ChildItem -LiteralPath $testResults -Recurse -File |
            Where-Object { $_.Name -like '*.cobertura.xml' -or $_.Name -eq 'cobertura-coverage.xml' } |
            # The .NET collector also leaves a copy of each report in a per-run folder; the copies would only be merged with themselves.
            Where-Object { $_.FullName -notmatch '[\\/]In[\\/]' })
}
if ($reports.Count -eq 0) { throw 'No coverage reports found under artifacts/test. Run ./build.ps1 test-unit first.' }

if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }

# The reports are copied under numbered names into one folder that a single pattern names: a list of every report's path
# outgrew the longest command line Windows starts a program with. A report keeps the absolute paths of its sources.
$staging = Join-Path $Context.ArtifactsRoot 'coverage-input'
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
$null = New-Item -ItemType Directory -Path $staging
$number = 0
foreach ($report in $reports) {
    $number++
    Copy-Item -LiteralPath $report.FullName -Destination (Join-Path $staging ('{0:D4}.cobertura.xml' -f $number))
}

Invoke-Tool dotnet tool run reportgenerator -- "-reports:$(Join-Path $staging '*.cobertura.xml')" "-targetdir:$target" '-reporttypes:Cobertura;Html;JsonSummary;MarkdownSummaryGithub' '-verbosity:Warning'
Remove-Item -LiteralPath $staging -Recurse -Force

Write-Host "Merged $($reports.Count) report(s) into artifacts/coverage (Cobertura.xml, index.html, Summary.json)."
