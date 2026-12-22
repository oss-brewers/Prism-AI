#requires -Version 7
<#
.SYNOPSIS
    Prints the tables of the report from the result files in results/, so that no figure is copied by hand.
#>
[CmdletBinding()]
param([string] $Results = (Join-Path $PSScriptRoot 'results'))

$ErrorActionPreference = 'Stop'
$invariant = [Globalization.CultureInfo]::InvariantCulture
function F3($value) { if ($null -eq $value) { '—' } else { ([double] $value).ToString('0.000', $invariant) } }
function F1($value) { if ($null -eq $value) { '—' } else { ([double] $value).ToString('0.0', $invariant) } }
function N0($value) { if ($null -eq $value) { '—' } else { ([double] $value).ToString('N0', $invariant) } }

$runs = Get-ChildItem $Results -Filter '*.json' | Where-Object Name -notlike 'trial-*' | ForEach-Object {
    $run = Get-Content -Raw $_.FullName | ConvertFrom-Json
    $run | Add-Member -NotePropertyName file -NotePropertyValue $_.BaseName -PassThru
}
$platforms = @('windows-x64', 'linux-x64', 'linux-arm64')
$packs = @('a-large', 'b-compact', 'c-balanced', 'd-balanced-sequence')

foreach ($platform in $platforms) {
    $main = $packs | ForEach-Object { $name = "$_-$platform"; $runs | Where-Object file -eq $name } | Where-Object { $_ }
    if (-not $main) { continue }

    "`n### Quality on the generated set — $platform`n"
    '| Pack | Pages | Region F1, digital | Region F1, scanned | Reading order, digital | Reading order, scanned | Pages in perfect order | Character accuracy, scanned | Cell F1, digital | Cell F1, scanned | Tables found |'
    '|---|---|---|---|---|---|---|---|---|---|---|'
    foreach ($run in $main) {
        $d = $run.summary.digital; $s = $run.summary.scanned; $a = $run.summary.all
        "| $($run.pack) | $($run.pages) | $(F3 $d.regionF1) | $(F3 $s.regionF1) | $(F3 $d.readingOrderSuccessor) | $(F3 $s.readingOrderSuccessor) | $($a.pagesInPerfectOrder) of $($a.pages) | $(F3 $s.characterAccuracy) | $(F3 $d.cellContentF1) | $(F3 $s.cellContentF1) | $($a.tablesFound) of $($a.tables) |"
    }

    "`n### Character accuracy on scanned pages by language, and cells by kind of table — $platform`n"
    '| Pack | English | German | Chinese | Bordered tables, all pages | Borderless tables, all pages | Cell structure F1, all pages |'
    '|---|---|---|---|---|---|---|'
    foreach ($run in $main) {
        $s = $run.summary.scanned; $a = $run.summary.all
        "| $($run.pack) | $(F3 $s.characterAccuracyByLanguage.en) | $(F3 $s.characterAccuracyByLanguage.de) | $(F3 $s.characterAccuracyByLanguage.zh) | $(F3 $a.cellContentF1ByKind.'table-bordered') | $(F3 $a.cellContentF1ByKind.'table-borderless') | $(F3 $a.cellStructureF1) |"
    }

    "`n### Region F1 by class, all pages — $platform`n"
    $classes = @('title', 'text', 'list', 'table', 'figure', 'caption', 'header', 'footer')
    '| Pack | ' + ($classes -join ' | ') + ' | All classes | Any class |'
    '|---|' + ('---|' * ($classes.Count + 2))
    foreach ($run in $main) {
        $a = $run.summary.all
        "| $($run.pack) | " + (($classes | ForEach-Object { F3 $a.regionF1ByClass.$_.f1 }) -join ' | ') + " | $(F3 $a.regionF1) | $(F3 $a.regionF1AnyClass) |"
    }

    "`n### Throughput and memory — $platform`n"
    '| Pack | Threads | Digital, ms per page (mean, median, slowest) | Digital, pages/min | Scanned, ms per page (mean, median, slowest) | Scanned, pages/min | Peak working set, MiB | Models load, ms | First pages (warm-up), ms |'
    '|---|---|---|---|---|---|---|---|---|'
    foreach ($run in $main) {
        $d = $run.summary.digital; $s = $run.summary.scanned
        "| $($run.pack) | $($run.environment.threads) | $(N0 $d.meanMilliseconds), $(N0 $d.medianMilliseconds), $(N0 $d.slowestMilliseconds) | $(F1 $d.pagesPerMinute) | $(N0 $s.meanMilliseconds), $(N0 $s.medianMilliseconds), $(N0 $s.slowestMilliseconds) | $(F1 $s.pagesPerMinute) | $(N0 $run.peakWorkingSetMiB) | $(N0 $run.loadMilliseconds) | $(N0 $run.warmUpMilliseconds) |"
    }

    "`n### Where the time goes, mean ms per page — $platform`n"
    $stages = @('embedded-text', 'render', 'layout', 'lines', 'text-detection', 'text-recognition', 'tables', 'order')
    '| Pack | Pages | ' + ($stages -join ' | ') + ' |'
    '|---|---|' + ('---|' * $stages.Count)
    foreach ($run in $main) {
        foreach ($kind in 'digital', 'scanned') {
            $part = $run.summary.$kind
            "| $($run.pack) | $kind | " + (($stages | ForEach-Object { if ($null -eq $part.meanMillisecondsByStage.$_) { '—' } else { N0 $part.meanMillisecondsByStage.$_ } }) -join ' | ') + ' |'
        }
    }

    $real = $runs | Where-Object { $_.file -like "*-real-pages-$platform" } | Sort-Object file
    if ($real) {
        "`n### Region detection on real pages — $platform`n"
        $realClasses = @('title', 'text', 'list', 'table', 'figure', 'caption', 'header', 'footer', 'formula')
        '| Pack | Pages | ' + ($realClasses -join ' | ') + ' | All classes | Any class | Taken for scans |'
        '|---|---|' + ('---|' * ($realClasses.Count + 3))
        foreach ($run in $real) {
            $a = $run.summary.all
            "| $($run.pack) | $($a.pages) | " + (($realClasses | ForEach-Object { F3 $a.regionF1ByClass.$_.f1 }) -join ' | ') + " | $(F3 $a.regionF1) | $(F3 $a.regionF1AnyClass) | $($a.misclassified) |"
        }

        "`nTruth regions per class: " + (($realClasses | ForEach-Object { "$_ $($real[0].summary.all.regionF1ByClass.$_.truth)" }) -join ', ') + '.'
        foreach ($run in $real) {
            $kinds = $run.perPage | Group-Object category | Sort-Object Name | ForEach-Object {
                $right = 0; $wrong = 0; $missed = 0
                foreach ($page in $_.Group) { foreach ($entry in $page.regions.PSObject.Properties) { $right += $entry.Value.right; $wrong += $entry.Value.wrong; $missed += $entry.Value.missed } }
                "$($_.Name.Replace('_', ' ')) $(F3 (2 * $right / [Math]::Max(1, 2 * $right + $wrong + $missed))) ($($_.Count) pages)"
            }
            "`n$($run.pack), region F1 by kind of document: " + ($kinds -join '; ') + '.'
        }
    }

    $variants = $runs | Where-Object { $_.file -like "*-$platform" -and $_.file -notlike '*-real-pages-*' -and $_.file -notin ($packs | ForEach-Object { "$_-$platform" }) } | Sort-Object file
    if ($variants) {
        "`n### Variants — $platform`n"
        '| Run | Region F1 | Reading order | Pages in perfect order | Cell F1, digital | Cell F1, scanned | Cells, bordered | Cells, borderless | Digital, pages/min | Scanned, pages/min | Peak working set, MiB |'
        '|---|---|---|---|---|---|---|---|---|---|---|'
        foreach ($run in $variants) {
            $a = $run.summary.all; $d = $run.summary.digital; $s = $run.summary.scanned
            "| $($run.file.Replace("-$platform", '')) | $(F3 $a.regionF1) | $(F3 $a.readingOrderSuccessor) | $($a.pagesInPerfectOrder) of $($a.pages) | $(F3 $d.cellContentF1) | $(F3 $s.cellContentF1) | $(F3 $a.cellContentF1ByKind.'table-bordered') | $(F3 $a.cellContentF1ByKind.'table-borderless') | $(F1 $d.pagesPerMinute) | $(F1 $s.pagesPerMinute) | $(N0 $run.peakWorkingSetMiB) |"
        }
    }
}

foreach ($trial in Get-ChildItem $Results -Filter 'trial-*.json') {
    $data = Get-Content -Raw $trial.FullName | ConvertFrom-Json
    "`n### Containment trial — $($trial.BaseName.Replace('trial-', '')) ($($data.environment.os))`n"
    "Resident limit $($data.residentLimitMiB) MiB, managed heap limit $($data.heapLimitMiB) MiB. The parent survived: $($data.parentSurvived). Every scenario ended as expected: $($data.allHeld).`n"
    '| Scenario | What happened | Child exit code | Peak resident, MiB | New child ready, ms | Next page done after, ms | As expected |'
    '|---|---|---|---|---|---|---|'
    foreach ($row in $data.scenarios) {
        $outcome = [string] $row.outcome
        if ($outcome -match '"error":"([^"]+)"') { $outcome = "answered with the error $($Matches[1])" }
        elseif ($outcome -match '"ok":true') { $outcome = 'answered' }
        "| $($row.scenario) | $outcome | $(if ($null -eq $row.exitCode) { 'stayed alive' } else { $row.exitCode }) | $($row.peakResidentMiB) | $(if ($null -eq $row.restartMilliseconds) { '—' } else { N0 $row.restartMilliseconds }) | $(N0 $row.firstPageAfterMilliseconds) | $(if ($row.held) { 'yes' } else { 'NO' }) |"
    }
}
