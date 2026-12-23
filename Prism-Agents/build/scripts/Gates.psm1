# The gates of Prism-Agents' build (design/Prism-Agents/implementation/00-solution-structure-and-bootstrap.md, sections 6 and 8; WP-0.2).
# build.ps1 imports this module; build/tests/*.Tests.ps1 test it (Pester 3: Invoke-Pester build/tests).

Set-StrictMode -Version Latest

# Thresholds of document 00, section 8: the core packages 90% of lines and 80% of branches, every adapter 80% and 70%,
# changed lines 90%. The adapters are the source projects that are not core; a project is held to its threshold once it exists.
$script:CoreProjects = @('Prism.Agents.Abstractions', 'Prism.Agents')
$script:CoreThreshold = [pscustomobject]@{ Lines = 0.90; Branches = 0.80 }
$script:AdapterThreshold = [pscustomobject]@{ Lines = 0.80; Branches = 0.70 }

# Outside the measure (design 13, section 11: an exclusion needs a reason here): code that a source generator writes into obj/, such as the
# configuration binder's BindingExtensions.g.cs. It is the generator's code, tested by its authors, not ours.
$script:ExcludedFiles = @('*/obj/*', '*.g.cs')

# The threshold of each source project: core thresholds for the two core packages, adapter thresholds for the others.
function Get-CoverageThresholds {
    param([string[]] $Projects = @($script:CoreProjects))
    $thresholds = @{}
    foreach ($p in $Projects) { $thresholds[$p] = if ($p -in $script:CoreProjects) { $script:CoreThreshold } else { $script:AdapterThreshold } }
    return $thresholds
}

# Merges cobertura reports: a line is covered when any report hit it, and its covered branches are the most any report covered.
# Returns package -> file -> line -> [Hit, BranchesCovered, Branches].
function Merge-Coverage {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Reports)
    $merged = @{}
    foreach ($report in $Reports) {
        [xml] $xml = Get-Content -LiteralPath $report -Raw
        foreach ($package in $xml.SelectNodes('/coverage/packages/package')) {
            $name = $package.GetAttribute('name')
            if (-not $merged.ContainsKey($name)) { $merged[$name] = @{} }
            foreach ($class in $package.SelectNodes('classes/class')) {
                $file = ($class.GetAttribute('filename') -replace '\\', '/')
                if ($script:ExcludedFiles | Where-Object { $file -like $_ }) { continue }
                if (-not $merged[$name].ContainsKey($file)) { $merged[$name][$file] = @{} }
                $lines = $merged[$name][$file]
                foreach ($line in $class.SelectNodes('lines/line')) {
                    $number = [int] $line.GetAttribute('number')
                    $hit = [int] $line.GetAttribute('hits') -gt 0
                    $covered = 0; $total = 0
                    if ($line.GetAttribute('branch') -eq 'True' -and $line.GetAttribute('condition-coverage') -match '\((\d+)/(\d+)\)') {
                        $covered = [int] $Matches[1]; $total = [int] $Matches[2]
                    }
                    if ($lines.ContainsKey($number)) {
                        $old = $lines[$number]
                        $lines[$number] = @(($old[0] -or $hit), [Math]::Max($old[1], $covered), [Math]::Max($old[2], $total))
                    }
                    else { $lines[$number] = @($hit, $covered, $total) }
                }
            }
        }
    }
    return $merged
}

# One row for each package: covered and coverable lines, covered and coverable branches, and the two rates.
function Get-CoverageSummary {
    param([Parameter(Mandatory)] [hashtable] $Merged)
    foreach ($package in ($Merged.Keys | Sort-Object)) {
        $covered = 0; $valid = 0; $branchesCovered = 0; $branches = 0
        foreach ($file in $Merged[$package].Keys) {
            foreach ($line in $Merged[$package][$file].Values) {
                $valid++; if ($line[0]) { $covered++ }
                $branchesCovered += $line[1]; $branches += $line[2]
            }
        }
        [pscustomobject]@{
            Package = $package; Covered = $covered; Valid = $valid; Rate = if ($valid -eq 0) { 1.0 } else { $covered / $valid }
            BranchesCovered = $branchesCovered; Branches = $branches; BranchRate = if ($branches -eq 0) { 1.0 } else { $branchesCovered / $branches }
        }
    }
}

# The projects under a threshold, each named with its rate and the threshold, for lines and for branches.
function Test-CoverageThresholds {
    param([Parameter(Mandatory)] [object[]] $Summary, [Parameter(Mandatory)] [hashtable] $Thresholds)
    foreach ($row in $Summary) {
        if (-not $Thresholds.ContainsKey($row.Package)) { continue }
        $t = $Thresholds[$row.Package]
        if ($row.Rate -lt $t.Lines) { '{0}: {1:P1} of lines covered, below the threshold of {2:P0}' -f $row.Package, $row.Rate, $t.Lines }
        if ($row.BranchRate -lt $t.Branches) { '{0}: {1:P1} of branches covered, below the threshold of {2:P0}' -f $row.Package, $row.BranchRate, $t.Branches }
    }
}

# The projects with a threshold for which no report recorded anything.
function Test-CoverageRecorded {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Summary, [Parameter(Mandatory)] [hashtable] $Thresholds)
    $recorded = @($Summary | ForEach-Object { $_.Package })
    foreach ($project in ($Thresholds.Keys | Sort-Object)) { if ($project -notin $recorded) { "${project}: no coverage was recorded" } }
}

# The lines a branch changed, from a unified diff with no context: file -> line numbers.
function Get-ChangedLines {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Diff, [string] $Root = '')
    $changed = @{}; $file = $null
    foreach ($line in $Diff) {
        if ($line -match '^\+\+\+ b/(.+)$') {
            $file = if ($Root) { (Join-Path $Root $Matches[1]) -replace '\\', '/' } else { $Matches[1] }
            continue
        }
        if ($file -and $line -match '^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@') {
            $start = [int] $Matches[1]; $count = if ($Matches[2]) { [int] $Matches[2] } else { 1 }
            if (-not $changed.ContainsKey($file)) { $changed[$file] = New-Object System.Collections.Generic.List[int] }
            for ($i = 0; $i -lt $count; $i++) { $changed[$file].Add($start + $i) }
        }
    }
    return $changed
}

# The share of changed coverable lines that are covered; fails below the minimum, naming the uncovered lines.
function Test-ChangedLineCoverage {
    param([Parameter(Mandatory)] [hashtable] $Merged, [Parameter(Mandatory)] [hashtable] $Changed, [double] $Minimum = 0.90)
    $byFile = @{}
    foreach ($package in $Merged.Keys) { foreach ($file in $Merged[$package].Keys) { $byFile[$file.ToLowerInvariant()] = $Merged[$package][$file] } }
    $covered = 0; $valid = 0; $missed = New-Object System.Collections.Generic.List[string]
    foreach ($file in $Changed.Keys) {
        $lines = $byFile[($file -replace '\\', '/').ToLowerInvariant()]
        if (-not $lines) { continue }
        foreach ($number in $Changed[$file]) {
            if ($lines.ContainsKey($number)) {
                $valid++
                if ($lines[$number][0]) { $covered++ } else { $missed.Add("$($file):$number") }
            }
        }
    }
    $rate = if ($valid -eq 0) { 1.0 } else { $covered / $valid }
    [pscustomobject]@{ Covered = $covered; Valid = $valid; Rate = $rate; Passed = $rate -ge $Minimum; Missed = $missed.ToArray() }
}

# The packages whose licence is not on the allow-list, each named with its version and licence.
# A package on the test-only list passes when every project that uses it is a test project (its Projects property, when given).
function Test-Licences {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Packages, [Parameter(Mandatory)] [string[]] $Allowed, [string[]] $TestOnly = @())
    foreach ($package in $Packages) {
        if ($package.Licence -and $package.Licence -in $Allowed) { continue }
        $projects = @(if ($package.PSObject.Properties['Projects']) { $package.Projects })
        if ($package.Id -in $TestOnly -and $projects.Count -gt 0 -and -not ($projects | Where-Object { $_ -notmatch '(^|[\\/])tests[\\/]' })) { continue }
        $where = if ($package.Id -in $TestOnly) { ' (allowed in test projects only, but used by ' + (($projects | Where-Object { $_ -notmatch '(^|[\\/])tests[\\/]' } | ForEach-Object { Split-Path $_ -Leaf }) -join ', ') + ')' } else { '' }
        '{0} {1}: {2}{3}' -f $package.Id, $package.Version, ($package.Licence ?? 'no licence metadata'), $where
    }
}

# A licence recognised from the text of a licence file packed in a package.
function Get-LicenceFromText([string] $Text) {
    if (-not $Text) { return $null }
    if ($Text -match 'MICROSOFT SOFTWARE LICENSE TERMS') { return 'LicenseRef-Microsoft-Software-License-Terms' }
    if ($Text -match 'Permission is hereby granted, free of charge') { return 'MIT' }
    if ($Text -match 'Apache License' -and $Text -match 'Version 2\.0') { return 'Apache-2.0' }
    if ($Text -match 'Redistribution and use in source and binary forms') {
        if ($Text -match 'Neither the name') { return 'BSD-3-Clause' } else { return 'BSD-2-Clause' }
    }
    if ($Text -match 'Permission to use, copy, modify, and/or distribute this software') { return 'ISC' }
    return $null
}

# The licence of a package from its nuspec: the expression, or a known licence behind a licence file or URL.
function Get-PackageLicence {
    param([Parameter(Mandatory)] [string] $Id, [Parameter(Mandatory)] [string] $Version, [string] $PackagesRoot = (Join-Path $HOME '.nuget/packages'))
    $nuspec = Get-ChildItem (Join-Path $PackagesRoot "$($Id.ToLowerInvariant())/$($Version.ToLowerInvariant())") -Filter *.nuspec -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $nuspec) { return $null }
    [xml] $xml = Get-Content $nuspec.FullName -Raw
    $metadata = $xml.package.metadata
    $licenceNode = $metadata.SelectSingleNode("*[local-name()='license']")
    if ($licenceNode -and $licenceNode.GetAttribute('type') -eq 'expression') { return $licenceNode.InnerText.Trim() }
    if ($licenceNode -and $licenceNode.GetAttribute('type') -eq 'file') {
        $file = Join-Path $nuspec.DirectoryName $licenceNode.InnerText.Trim()
        if (Test-Path -LiteralPath $file) { return (Get-LicenceFromText (Get-Content -LiteralPath $file -Raw)) ?? "LicenseRef-file ($($licenceNode.InnerText.Trim()))" }
    }
    $url = $metadata.SelectSingleNode("*[local-name()='licenseUrl']")
    if ($url) {
        switch -Regex ($url.InnerText) {
            'apache\.org/licenses/LICENSE-2\.0|/Apache-2\.0' { return 'Apache-2.0' }
            'opensource\.org/licenses/MIT|/MIT($|\b)|licenses/mit' { return 'MIT' }
            'go\.microsoft\.com/fwlink/\?LinkId=329770|dotnet\.microsoft\.com/.*license' { return 'MIT' }
            'BSD-3-Clause' { return 'BSD-3-Clause' }
            'BSD-2-Clause' { return 'BSD-2-Clause' }
            'postgresql\.org/about/licence' { return 'PostgreSQL' }
        }
    }
    return $null
}

# The requirement rows of the traceability matrix (implementation/11-traceability-matrix.md): requirement, priority, work packages,
# and the proving tests and other verifications of its last column.
function Get-ProvingTests {
    param([Parameter(Mandatory)] [string] $MatrixPath)
    foreach ($line in Get-Content -LiteralPath $MatrixPath) {
        if ($line -notmatch '^\| ((?:NFR-)?[A-Z]+-\d+) \| (Must|Should|Could|Won''t) \| ([^|]*) \| (.*) \|\s*$') { continue }
        $requirement = $Matches[1]; $priority = $Matches[2]; $packages = $Matches[3].Trim(); $cell = $Matches[4]
        $tests = [regex]::Matches($cell, '`([^`]+)`') | ForEach-Object { $_.Groups[1].Value } |
            Where-Object { $_ -match '^[A-Z][A-Za-z0-9]+(Tests|Benchmark)$' -or $_ -match '^TCK-[A-Z]+(-[A-Z]+)*$' } | Select-Object -Unique
        $others = $cell -split ';' | ForEach-Object { ($_ -replace '`', '').Trim() } | Where-Object { $_ -match '^(Gate|Pipeline|Review|External)\b' }
        [pscustomobject]@{ Requirement = $requirement; Priority = $priority; WorkPackages = $packages; Tests = @($tests); Other = @($others) }
    }
}

# Whether a test class is declared in the sources and present in a compiled assembly.
function Find-TestClass {
    param([Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $SourceFiles, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Assemblies)
    $class = if ($Name -match '^TCK-') { (($Name -replace '^TCK-', '') -split '-' | ForEach-Object { $_.Substring(0, 1) + $_.Substring(1).ToLowerInvariant() }) -join '' } else { $Name }
    if ($Name -match '^TCK-') { $class += 'ConformanceTests' }
    $pattern = "class\s+$([regex]::Escape($class))\b"
    $inSource = $false
    foreach ($file in $SourceFiles) { if (Select-String -LiteralPath $file -Pattern $pattern -Quiet) { $inSource = $true; break } }
    $inAssembly = $false
    foreach ($assembly in $Assemblies) {
        if ([System.Text.Encoding]::Latin1.GetString([System.IO.File]::ReadAllBytes($assembly)).Contains($class)) { $inAssembly = $true; break }
    }
    [pscustomobject]@{ Name = $Name; Class = $class; InSource = $inSource; InAssembly = $inAssembly; Found = $inSource -and $inAssembly }
}

# The work packages of the phase documents that STATUS.md has no row for.
function Test-StatusRows {
    param([Parameter(Mandatory)] [string] $StatusPath, [Parameter(Mandatory)] [string] $ImplementationDirectory)
    $packages = Get-ChildItem $ImplementationDirectory -File | Where-Object Name -Match '^(0[1-9]|10)-phase-.*\.md$' |
        ForEach-Object { Select-String -LiteralPath $_.FullName -Pattern '^### WP-(\d+\.\d+)' } | ForEach-Object { $_.Matches[0].Groups[1].Value }
    $status = Get-Content -LiteralPath $StatusPath -Raw
    foreach ($wp in $packages) {
        if ($status -notmatch "(?m)^\| $([regex]::Escape($wp)) \| [^|]+ \| [^|]+ \| [^|]+ \| (Not started|In progress|In review|Done)\b") { "WP-$wp has no row with a status in STATUS.md" }
    }
}

# The requirements of the requirements document that the matrix has no row for.
function Test-MatrixRows {
    param([Parameter(Mandatory)] [string] $RequirementsPath, [Parameter(Mandatory)] [string] $MatrixPath)
    $required = Select-String -LiteralPath $RequirementsPath -Pattern '^\| ((?:NFR-)?[A-Z]+-\d+) \|' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Select-Object -Unique
    $traced = @(Get-ProvingTests -MatrixPath $MatrixPath | ForEach-Object { $_.Requirement })
    foreach ($id in $required) { if ($id -notin $traced) { "$id has no row in the traceability matrix" } }
}

# The documentation build (NFR-MNT-2, WP-0.2): every code fence is closed, and every relative link outside code points at a file or folder
# that exists. Links to the web and to anchors of the same page are not followed.
function Test-MarkdownDocuments {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Files)
    foreach ($file in $Files) {
        $fence = $null; $fenceLine = 0; $number = 0
        foreach ($line in Get-Content -LiteralPath $file) {
            $number++
            if ($line -match '^\s*(```|~~~)') {
                if ($null -eq $fence) { $fence = $Matches[1]; $fenceLine = $number } elseif ($line.Trim().StartsWith($fence)) { $fence = $null }
                continue
            }
            if ($null -ne $fence) { continue }
            $text = [regex]::Replace($line, '`[^`]*`', '')
            foreach ($match in [regex]::Matches($text, '\[[^\]]*\]\(([^)\s]+)(?:\s+"[^"]*")?\)')) {
                $target = $match.Groups[1].Value
                if ($target -match '^(https?:|mailto:|#)') { continue }
                $path = [uri]::UnescapeDataString(($target -split '[#?]')[0])
                if (-not $path) { continue }
                $resolved = Join-Path (Split-Path -Parent $file) $path
                if (-not (Test-Path -LiteralPath $resolved)) { "${file}:${number}: the link '$target' points at nothing" }
            }
        }
        if ($null -ne $fence) { "${file}:${fenceLine}: the code fence opened here is never closed" }
    }
}

# The release check (WP-9.7 completes it): every named proving test exists, every packable project declares Apache-2.0, the notices are
# present and current, and the matrix and status are complete. Writes the report and returns the failures.
function Invoke-ReleaseCheck {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $PlanRoot, [string] $ReportPath = (Join-Path $Root 'build/release/release-report.md'), [string] $Configuration = 'Debug')
    $failures = New-Object System.Collections.Generic.List[string]
    $report = New-Object System.Text.StringBuilder
    [void]$report.AppendLine('# Prism-Agents release report').AppendLine()
    [void]$report.AppendLine("Generated by ``build.ps1 release-check`` at commit $(git -C $Root rev-parse --short HEAD 2>$null).").AppendLine()
    $sources = @(Get-ChildItem (Join-Path $Root 'tests'), (Join-Path $Root 'src') -Recurse -Filter *.cs -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } | ForEach-Object FullName)
    $assemblies = @(Get-ChildItem (Join-Path $Root 'tests') -Recurse -Filter 'Prism.Agents*.dll' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "[\\/]bin[\\/]$Configuration[\\/]" } | ForEach-Object FullName | Select-Object -Unique)
    $rows = @(Get-ProvingTests -MatrixPath (Join-Path $PlanRoot 'implementation/11-traceability-matrix.md'))
    $names = @($rows | ForEach-Object { $_.Tests } | Select-Object -Unique | Sort-Object)
    $missing = @($names | Where-Object { -not (Find-TestClass -Name $_ -SourceFiles $sources -Assemblies $assemblies).Found })
    [void]$report.AppendLine('## 1. Proving tests').AppendLine()
    [void]$report.AppendLine("$($names.Count) test classes and suites are named by the matrix; $($names.Count - $missing.Count) were found.").AppendLine()
    foreach ($name in $missing) {
        $requirements = ($rows | Where-Object { $_.Tests -contains $name } | ForEach-Object { "$($_.Requirement) ($($_.Priority))" }) -join ', '
        [void]$report.AppendLine("- ``$name``: not found (needed by $requirements)")
        $failures.Add("The proving test $name is not found (needed by $requirements)")
    }
    $gaps = @(Test-MatrixRows -RequirementsPath (Join-Path $PlanRoot 'product/requirements/system-requirements.md') -MatrixPath (Join-Path $PlanRoot 'implementation/11-traceability-matrix.md')) +
        @(Test-StatusRows -StatusPath (Join-Path $PlanRoot 'implementation/STATUS.md') -ImplementationDirectory (Join-Path $PlanRoot 'implementation'))
    [void]$report.AppendLine().AppendLine('## 2. Matrix and status').AppendLine().AppendLine("Gaps: $($gaps.Count).").AppendLine()
    $gaps | ForEach-Object { $failures.Add($_) }
    $props = Get-Content (Join-Path $Root 'Directory.Build.props') -Raw
    if ($props -notmatch '<PackageLicenseExpression>Apache-2\.0</PackageLicenseExpression>') { $failures.Add('Directory.Build.props does not declare PackageLicenseExpression Apache-2.0') }
    Get-ChildItem (Join-Path $Root 'src') -Recurse -Filter *.csproj | Where-Object { (Get-Content $_.FullName -Raw) -match '<PackageLicenseExpression>(?!Apache-2\.0)' } |
        ForEach-Object { $failures.Add("$($_.Name) overrides the licence expression") }
    $notices = Join-Path $Root 'THIRD-PARTY-NOTICES.txt'
    if (-not ((Test-Path $notices) -and ((Get-Item $notices).LastWriteTimeUtc -ge (Get-Item (Join-Path $Root 'Directory.Packages.props')).LastWriteTimeUtc))) {
        $failures.Add('THIRD-PARTY-NOTICES.txt is missing or older than Directory.Packages.props: run build.ps1 licences')
    }
    [void]$report.AppendLine('## Verdict').AppendLine()
    if ($failures.Count -eq 0) { [void]$report.AppendLine('Every check passed.') } else { [void]$report.AppendLine("$($failures.Count) check(s) failed.") }
    New-Item -ItemType Directory -Force -Path (Split-Path $ReportPath) | Out-Null
    Set-Content -LiteralPath $ReportPath -Value $report.ToString() -Encoding utf8
    return $failures.ToArray()
}

Export-ModuleMember -Function Get-CoverageThresholds, Merge-Coverage, Get-CoverageSummary, Test-CoverageThresholds, Test-CoverageRecorded, Get-ChangedLines,
    Test-ChangedLineCoverage, Test-Licences, Test-MarkdownDocuments, Get-PackageLicence, Get-LicenceFromText, Get-ProvingTests, Find-TestClass, Test-StatusRows, Test-MatrixRows, Invoke-ReleaseCheck
