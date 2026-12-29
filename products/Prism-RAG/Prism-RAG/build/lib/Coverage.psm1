# The logic of the coverage gate, kept apart from the script that runs it so that it can be tested.
# Everything here works on values: text, parsed JSON and lists of lines. Nothing reads git or the disk
# except Read-CoverageReport and Read-CoverageThresholds.

Set-StrictMode -Version Latest

<#
    Turns a glob into a regular expression. "**" crosses folders, "*" stays inside one, "?" is one character.
    Paths are compared with forward slashes and without regard to case.
#>
function ConvertTo-GlobRegex {
    param([Parameter(Mandatory)][string]$Glob)

    $pattern = [regex]::Escape($Glob.Replace('\', '/'))
    $pattern = $pattern.Replace('\*\*/', '(?:.*/)?').Replace('\*\*', '.*').Replace('\*', '[^/]*').Replace('\?', '[^/]')
    return "^$pattern$"
}

function Test-Glob {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value, [string[]]$Globs)

    foreach ($glob in @($Globs)) {
        if ($glob -and $Value.Replace('\', '/') -match (ConvertTo-GlobRegex $glob)) { return $true }
    }
    return $false
}

function Read-CoverageThresholds {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { throw "The coverage thresholds file '$Path' does not exist." }
    try { return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable }
    catch { throw "The coverage thresholds file '$Path' is not valid JSON: $($_.Exception.Message)" }
}

<#
    Reads a Cobertura report (the merged one that ReportGenerator writes) into one record per coverable line:
    Package, Class, File (relative to the solution root, forward slashes), Number, Covered, BranchesCovered, BranchesTotal.
#>
function Read-CoverageReport {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$SolutionRoot)

    if (-not (Test-Path -LiteralPath $Path)) { throw "The coverage report '$Path' does not exist. Run ./build.ps1 coverage first." }

    try { [xml]$document = Get-Content -LiteralPath $Path -Raw }
    catch { throw "The coverage report '$Path' is not well-formed XML: $($_.Exception.Message)" }

    return ConvertFrom-CoberturaDocument -Document $document -SolutionRoot $SolutionRoot -Source $Path
}

function ConvertFrom-CoberturaDocument {
    param([Parameter(Mandatory)][xml]$Document, [Parameter(Mandatory)][string]$SolutionRoot, [string]$Source = 'the coverage report')

    $coverage = $Document.SelectSingleNode('/coverage')
    if ($null -eq $coverage) { throw "$Source is not a Cobertura report: it has no <coverage> root element." }

    $root = $SolutionRoot.Replace('\', '/').TrimEnd('/') + '/'

    # A merged report can list the same source line under two classes that share a file (a type and its
    # generic sibling, for example). A line counts once: it is covered when any listing of it is covered.
    $lines = [ordered]@{}

    foreach ($class in $Document.SelectNodes('/coverage/packages/package/classes/class')) {
        $package = $class.ParentNode.ParentNode.GetAttribute('name')
        $file = $class.GetAttribute('filename').Replace('\', '/')
        if ($file.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) { $file = $file.Substring($root.Length) }

        # A class lists its lines once directly and once per method; the direct list is the complete one.
        foreach ($line in $class.SelectNodes('lines/line')) {
            $covered = 0
            $total = 0
            $condition = $line.GetAttribute('condition-coverage')
            if ($condition -match '\((\d+)/(\d+)\)') {
                $covered = [int]$Matches[1]
                $total = [int]$Matches[2]
            }

            $number = [int]$line.GetAttribute('number')
            $isCovered = ([long]$line.GetAttribute('hits')) -gt 0
            $key = "$file|$number"

            if ($lines.Contains($key)) {
                $existing = $lines[$key]
                $existing.Covered = $existing.Covered -or $isCovered
                $existing.BranchesCovered = [math]::Max($existing.BranchesCovered, $covered)
                $existing.BranchesTotal = [math]::Max($existing.BranchesTotal, $total)
                continue
            }

            $lines[$key] = [pscustomobject]@{
                Package         = $package
                Class           = $class.GetAttribute('name')
                File            = $file
                Number          = $number
                Covered         = $isCovered
                BranchesCovered = $covered
                BranchesTotal   = $total
            }
        }
    }

    # Emitted one by one: callers collect them with @( ), which also gives an empty array for an empty report.
    return @($lines.Values)
}

function Get-WebWorkspace([string]$File) {
    # "src/Clients/prismrag-client-ts/src/index.ts" belongs to the workspace "src/Clients/prismrag-client-ts".
    $index = $File.IndexOf('/src/', [System.StringComparison]::Ordinal)
    if ($index -gt 0) { return $File.Substring(0, $index) }
    return $File
}

function Get-Namespace([string]$Class) {
    $name = ($Class -split '[<`/+]')[0]
    $index = $name.LastIndexOf('.')
    if ($index -lt 0) { return '' }
    return $name.Substring(0, $index)
}

function Get-Setting($Table, [string]$Key, $Default = $null) {
    if ($null -ne $Table -and $Table.ContainsKey($Key)) { return $Table[$Key] }
    return $Default
}

<#
    Decides which unit and which thresholds a line belongs to. Returns $null for a line that is excluded.
    A web path wins over everything; then an exact assembly name; then a wildcard; then the default.
#>
function Resolve-CoverageUnit {
    param([Parameter(Mandatory)]$Line, [Parameter(Mandatory)][hashtable]$Thresholds)

    $exclude = Get-Setting $Thresholds 'exclude' @{}
    if (Test-Glob $Line.File (Get-Setting $exclude 'files' @())) { return $null }

    $groups = Get-Setting $Thresholds 'groups' @{}
    $default = $Thresholds['default']

    foreach ($name in $groups.Keys) {
        $group = $groups[$name]
        if (Test-Glob $Line.File (Get-Setting $group 'paths' @())) {
            if (Test-Glob $Line.File (Get-Setting $group 'excludeFiles' @())) { return $null }
            return [pscustomobject]@{ Unit = (Get-WebWorkspace $Line.File); Group = $name; Line = $group['line']; Branch = $group['branch'] }
        }
    }

    if (Test-Glob $Line.Package (Get-Setting $exclude 'assemblies' @())) { return $null }

    $match = $null
    foreach ($name in $groups.Keys) {
        $assemblies = @(Get-Setting $groups[$name] 'assemblies' @())
        if ($assemblies -contains $Line.Package) { $match = $name; break }
    }
    if ($null -eq $match) {
        foreach ($name in $groups.Keys) {
            if (Test-Glob $Line.Package (Get-Setting $groups[$name] 'assemblies' @())) { $match = $name; break }
        }
    }

    if ($null -eq $match) {
        return [pscustomobject]@{ Unit = $Line.Package; Group = 'default'; Line = $default['line']; Branch = $default['branch'] }
    }

    $group = $groups[$match]
    if (Test-Glob (Get-Namespace $Line.Class) (Get-Setting $group 'excludeNamespaces' @())) { return $null }
    return [pscustomobject]@{ Unit = $Line.Package; Group = $match; Line = $group['line']; Branch = $group['branch'] }
}

function Get-Percent([long]$Covered, [long]$Total) {
    if ($Total -eq 0) { return 100.0 }
    return [math]::Round(100.0 * $Covered / $Total, 2)
}

<# One row per assembly and per web workspace, with its coverage, its thresholds and whether it passes. #>
function Measure-Coverage {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Lines, [Parameter(Mandatory)][hashtable]$Thresholds)

    $units = [ordered]@{}
    foreach ($line in $Lines) {
        $unit = Resolve-CoverageUnit -Line $line -Thresholds $Thresholds
        if ($null -eq $unit) { continue }

        if (-not $units.Contains($unit.Unit)) {
            $units[$unit.Unit] = @{ Group = $unit.Group; LineThreshold = $unit.Line; BranchThreshold = $unit.Branch; Lines = 0; LinesCovered = 0; Branches = 0; BranchesCovered = 0 }
        }
        $entry = $units[$unit.Unit]
        $entry.Lines++
        if ($line.Covered) { $entry.LinesCovered++ }
        $entry.Branches += $line.BranchesTotal
        $entry.BranchesCovered += $line.BranchesCovered
    }

    $rows = foreach ($name in ($units.Keys | Sort-Object)) {
        $entry = $units[$name]
        $linePercent = Get-Percent $entry.LinesCovered $entry.Lines
        $branchPercent = Get-Percent $entry.BranchesCovered $entry.Branches
        [pscustomobject]@{
            Unit            = $name
            Group           = $entry.Group
            Lines           = $entry.Lines
            LinePercent     = $linePercent
            LineThreshold   = $entry.LineThreshold
            Branches        = $entry.Branches
            BranchPercent   = $branchPercent
            BranchThreshold = $entry.BranchThreshold
            Passed          = ($linePercent -ge $entry.LineThreshold) -and ($branchPercent -ge $entry.BranchThreshold)
        }
    }
    return , @($rows)
}

<#
    Reads the output of "git diff --unified=0" into a table: file (forward slashes, as git prints it) to the
    numbers of the lines that were added or changed. Only C# and TypeScript sources count.
#>
function Get-ChangedLines {
    param([AllowEmptyString()][string]$Diff)

    $changed = @{}
    $file = $null
    foreach ($text in ($Diff -split "`r?`n")) {
        if ($text -match '^\+\+\+ (?:b/)?(.+)$') {
            $file = $Matches[1].Trim()
            if ($file -eq '/dev/null' -or $file -notmatch '\.(cs|ts|tsx)$') { $file = $null }
            continue
        }
        if ($null -ne $file -and $text -match '^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@') {
            $start = [int]$Matches[1]
            $count = if ($Matches[2]) { [int]$Matches[2] } else { 1 }
            if ($count -eq 0) { continue }
            if (-not $changed.ContainsKey($file)) { $changed[$file] = [System.Collections.Generic.HashSet[int]]::new() }
            foreach ($number in $start..($start + $count - 1)) { [void]$changed[$file].Add($number) }
        }
    }
    return $changed
}

<#
    Coverage of the changed lines that are coverable and not excluded. PathPrefix is what git puts in front of
    a solution-relative path (for example "Prism-RAG/"), so that the diff and the report name files alike.
#>
function Measure-ChangedLineCoverage {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Lines,
        [Parameter(Mandatory)][hashtable]$Changed,
        [Parameter(Mandatory)][hashtable]$Thresholds,
        [string]$PathPrefix = ''
    )

    $coverable = 0
    $covered = 0
    $uncovered = [System.Collections.Generic.List[string]]::new()

    foreach ($line in $Lines) {
        $key = $PathPrefix + $line.File
        if (-not $Changed.ContainsKey($key) -or -not $Changed[$key].Contains($line.Number)) { continue }
        if ($null -eq (Resolve-CoverageUnit -Line $line -Thresholds $Thresholds)) { continue }

        $coverable++
        if ($line.Covered) { $covered++ } else { $uncovered.Add("$($line.File):$($line.Number)") }
    }

    $threshold = $Thresholds['changedLines']['line']
    $percent = Get-Percent $covered $coverable
    return [pscustomobject]@{
        Coverable = $coverable
        Covered   = $covered
        Percent   = $percent
        Threshold = $threshold
        Passed    = $percent -ge $threshold
        Uncovered = @($uncovered | Sort-Object -Unique)
    }
}

<# The gate's result as a Markdown table, for the console, the job summary and a pull-request comment. #>
function Format-CoverageTable {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Rows, $ChangedLines = $null)

    $text = [System.Collections.Generic.List[string]]::new()
    $text.Add('| Unit | Group | Line | Required | Branch | Required | Result |')
    $text.Add('|---|---|---|---|---|---|---|')
    foreach ($row in $Rows) {
        $result = if ($row.Passed) { 'pass' } else { '**FAIL**' }
        $text.Add("| $($row.Unit) | $($row.Group) | $($row.LinePercent) % | $($row.LineThreshold) % | $($row.BranchPercent) % | $($row.BranchThreshold) % | $result |")
    }
    if ($Rows.Count -eq 0) { $text.Add('| (no coverable code) |  |  |  |  |  | pass |') }

    if ($null -ne $ChangedLines) {
        $result = if ($ChangedLines.Passed) { 'pass' } else { '**FAIL**' }
        $text.Add('')
        $text.Add("Changed lines: $($ChangedLines.Covered) of $($ChangedLines.Coverable) coverable lines covered ($($ChangedLines.Percent) %, required $($ChangedLines.Threshold) %): $result")
    }
    return , $text.ToArray()
}

Export-ModuleMember -Function ConvertTo-GlobRegex, Test-Glob, Read-CoverageThresholds, Read-CoverageReport, ConvertFrom-CoberturaDocument,
    Resolve-CoverageUnit, Measure-Coverage, Get-ChangedLines, Measure-ChangedLineCoverage, Format-CoverageTable
