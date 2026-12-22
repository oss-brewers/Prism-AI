# Applies build/coverage-thresholds.json to the merged report and fails when an assembly, a web workspace or
# the changed lines fall below their threshold.
#
# -Projects limits the table to the named assemblies or workspaces.
# The changed lines are those that differ from the base commit: $env:COVERAGE_BASE when set, otherwise the
# merge base with origin/master, or the previous commit when HEAD is already on origin/master.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Coverage.psm1') -Force

Write-Step 'Applying the coverage thresholds'

$report = Join-Path $Context.ArtifactsRoot 'coverage/Cobertura.xml'
$thresholds = Read-CoverageThresholds -Path (Join-Path $Context.SolutionRoot 'build/coverage-thresholds.json')
$lines = @(Read-CoverageReport -Path $report -SolutionRoot $Context.SolutionRoot)

# Measure-Coverage hands back one array; wrapping it in @( ) again would nest it.
$rows = Measure-Coverage -Lines $lines -Thresholds $thresholds
$selected = @(@($Context.Projects) + @($Context.Project) | Where-Object { $_ })
if ($selected.Count -gt 0) {
    $rows = @($rows | Where-Object { $selected -contains $_.Unit -or $selected -contains (Split-Path -Leaf $_.Unit) })
}

# --- changed lines -----------------------------------------------------------

$changedLines = $null
$repositoryRoot = (& git -C $Context.SolutionRoot rev-parse --show-toplevel 2>$null)
if ($LASTEXITCODE -eq 0 -and $repositoryRoot) {
    $base = $env:COVERAGE_BASE
    if (-not $base) {
        $head = (& git -C $Context.SolutionRoot rev-parse HEAD 2>$null)
        $mergeBase = (& git -C $Context.SolutionRoot merge-base HEAD origin/master 2>$null)
        if ($LASTEXITCODE -eq 0 -and $mergeBase -and $mergeBase -ne $head) { $base = $mergeBase }
        else {
            $previous = (& git -C $Context.SolutionRoot rev-parse --verify --quiet 'HEAD~1' 2>$null)
            if ($LASTEXITCODE -eq 0) { $base = $previous }
        }
    }

    if ($base) {
        $diff = (& git -C $Context.SolutionRoot diff --unified=0 $base -- '*.cs' '*.ts' '*.tsx' 2>$null) -join "`n"
        if ($LASTEXITCODE -eq 0) {
            $prefix = [System.IO.Path]::GetRelativePath($repositoryRoot, $Context.SolutionRoot).Replace('\', '/')
            $prefix = if ($prefix -eq '.') { '' } else { "$prefix/" }
            $changedLines = Measure-ChangedLineCoverage -Lines $lines -Changed (Get-ChangedLines $diff) -Thresholds $thresholds -PathPrefix $prefix
            Write-Host "Changed lines are measured against $($base.Substring(0, [Math]::Min(10, $base.Length)))."
        }
    }
}
$global:LASTEXITCODE = 0
if ($null -eq $changedLines) { Write-Host 'Changed-line coverage was skipped: there is no base commit to compare with.' }

# --- report ------------------------------------------------------------------

$table = Format-CoverageTable -Rows $rows -ChangedLines $changedLines
Write-Host ''
$table | ForEach-Object { Write-Host $_ }

$summary = Join-Path $Context.ArtifactsRoot 'coverage/gate.md'
[System.IO.File]::WriteAllLines($summary, [string[]](@('## Coverage gate', '') + $table))
if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value (@('## Coverage gate', '') + $table) }

$failed = @($rows | Where-Object { -not $_.Passed })
if ($null -ne $changedLines -and -not $changedLines.Passed) {
    Write-Host ''
    Write-Host 'Changed lines that no test covers:'
    $changedLines.Uncovered | Select-Object -First 40 | ForEach-Object { Write-Host "  $_" }
}

if ($failed.Count -gt 0 -or ($null -ne $changedLines -and -not $changedLines.Passed)) {
    Write-Host ''
    Write-Host "The coverage gate failed: $($failed.Count) unit(s) below their threshold$(if ($null -ne $changedLines -and -not $changedLines.Passed) { ', and the changed lines are below theirs' })."
    exit 1
}

Write-Host ''
Write-Host 'The coverage gate passed.'
exit 0
