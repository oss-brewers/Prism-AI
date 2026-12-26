#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Keeps the summary of the context layer's STATUS.md consistent with its work-package rows (work package C0.4).

.DESCRIPTION
    The plan of the context layer is in design/Prism-RAG/implementation, found relative to this product folder
    (products/Prism-RAG/Prism-RAG -> ../../../design/Prism-RAG). Its STATUS.md has a table of work packages per phase
    (| WP | Title | Size | Depends on | Status | Evidence |) and a summary table (section 1) that counts them.

    Without -Check, the summary's counts are rewritten from the rows. With -Check, nothing is written: the script
    exits 1 when the summary is stale or a row has a status that is not allowed. The platform's own status file,
    products/Prism-RAG/docs/implementation/STATUS.md, is no longer tracked by this target.

.EXAMPLE
    ./build.ps1 status
    ./build.ps1 status -Check
#>
[CmdletBinding()]
param(
    [hashtable]$Context,
    [switch]$Check
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($null -ne $Context -and $Context.Check) { $Check = $true }

$solutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$trackerPath = [System.IO.Path]::GetFullPath((Join-Path $solutionRoot '../../../design/Prism-RAG/implementation/STATUS.md'))
if (-not (Test-Path -LiteralPath $trackerPath)) {
    Write-Host "status: the plan's STATUS.md was not found at $trackerPath (it exists only in the monorepo)."
    exit 0
}

$utf8 = [System.Text.UTF8Encoding]::new($false)
$allowed = @('Not started', 'In progress', 'In review', 'Done', 'Blocked')
$lines = [System.IO.File]::ReadAllLines($trackerPath, $utf8)

function ConvertTo-Cells([string]$line) {
    $inner = $line.Trim().Trim('|')
    return @($inner.Split('|') | ForEach-Object { $_.Trim() })
}

# Count the rows of each phase.
$counts = @{}
$problems = [System.Collections.Generic.List[string]]::new()
foreach ($line in $lines) {
    if ($line -notmatch '^\|\s*C(\d)\.(\d+)\s*\|') { continue }
    $cells = ConvertTo-Cells $line
    if ($cells.Count -lt 6) { continue }
    $phase = "C$($Matches[1])"
    $status = $cells[4]
    if ($allowed -notcontains $status) { $problems.Add("$($cells[0]): status '$status' is not one of $($allowed -join ', ')"); continue }
    if (-not $counts.ContainsKey($phase)) { $counts[$phase] = @{ 'Not started' = 0; 'In progress' = 0; 'In review' = 0; 'Done' = 0; 'Blocked' = 0 } }
    $counts[$phase][$status]++
    if ($status -eq 'Done' -and -not $cells[5]) { $problems.Add("$($cells[0]): a done work package needs evidence") }
}

# Rewrite the summary rows: | C0 Title | packages | weeks | not started | in progress | in review | done |
$output = [System.Collections.Generic.List[string]]::new()
$total = @{ n = 0; weeks = 0.0; ns = 0; ip = 0; ir = 0; d = 0 }
foreach ($line in $lines) {
    if ($line -match '^\|\s*(C\d) [^|]+\|\s*(\d+)\s*\|\s*([\d.]+)\s*\|') {
        $phase = $Matches[1]; $n = [int]$Matches[2]; $w = [double]::Parse($Matches[3], [cultureinfo]::InvariantCulture)
        $c = $counts[$phase]
        if ($null -eq $c) { $problems.Add("$phase has no work-package rows"); $output.Add($line); continue }
        $sum = $c['Not started'] + $c['In progress'] + $c['In review'] + $c['Done'] + $c['Blocked']
        if ($sum -ne $n) { $problems.Add("$phase lists $n work packages in the summary and has $sum rows") }
        $cells = ConvertTo-Cells $line
        $line = "| $($cells[0]) | $n | $($cells[2]) | $($c['Not started'] + $c['Blocked']) | $($c['In progress']) | $($c['In review']) | $($c['Done']) |"
        $total.n += $n; $total.weeks += $w; $total.ns += $c['Not started'] + $c['Blocked']; $total.ip += $c['In progress']; $total.ir += $c['In review']; $total.d += $c['Done']
    }
    elseif ($line -match '^\|\s*\*\*Total\*\*') {
        $weeks = $total.weeks.ToString([cultureinfo]::InvariantCulture)
        $line = "| **Total** | **$($total.n)** | **$weeks** | **$($total.ns)** | **$($total.ip)** | **$($total.ir)** | **$($total.d)** |"
    }
    $output.Add($line)
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "status: $_" }
    exit 1
}

$current = [System.IO.File]::ReadAllText($trackerPath, $utf8)
$updated = ($output -join "`n") + "`n"
if ($Check) {
    if ($current.Replace("`r`n", "`n") -ne $updated) { Write-Host 'status: the summary of STATUS.md is stale: run ./build.ps1 status'; exit 1 }
    Write-Host 'status: STATUS.md is consistent.'
    exit 0
}
[System.IO.File]::WriteAllText($trackerPath, $updated, $utf8)
Write-Host "status: summary of $trackerPath regenerated."
