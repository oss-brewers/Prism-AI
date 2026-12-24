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

# The base classes of each conformance suite of Prism-Agents (design 13, section 6; docs/extending/conformance.md). A suite the table does not
# hold, such as Prism Gateway's TCK-MODEL, is another component's: its evidence is a record, not a class here.
$script:SuiteClasses = [ordered]@{
    'TCK-STORE' = @('StoreConformanceTests', 'RunStoreConformanceTests', 'StepJournalConformanceTests', 'SessionStoreConformanceTests', 'TenantStoreConformanceTests',
        'AuditStoreConformanceTests', 'FileStoreConformanceTests', 'ContextItemStoreConformanceTests', 'TenantDataStoreConformanceTests')
    'TCK-TENANCY' = @('StoreTenancyConformanceTests', 'TenancyConformance')
    'TCK-RUNHOST' = @('RunHostConformanceTests')
    'TCK-TOOL' = @('ToolProviderConformanceTests')
    'TCK-GUARD' = @('OutboundGuardConformanceTests')
    'TCK-SANDBOX' = @('SandboxProviderConformanceTests')
    'TCK-EXECUTOR' = @('ExecutorConformanceTests')
}

# Whether a test class is declared in the sources and present in a compiled assembly. A name matches a class of that name or one that ends with
# it (InMemoryRollingUpgradeTests for RollingUpgradeTests, McpExtractionParityTests for ExtractionParityTests); a suite matches its base classes.
# External is true for a suite of another component, which no class here proves.
function Find-TestClass {
    param([Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $SourceFiles, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Assemblies)
    $external = $Name -match '^TCK-' -and -not $script:SuiteClasses.Contains($Name)
    $classes = if ($Name -match '^TCK-') { @($script:SuiteClasses[$Name] | Where-Object { $_ }) } else { @($Name) }
    $declared = New-Object System.Collections.Generic.List[string]
    foreach ($file in $SourceFiles) {
        $text = Get-SourceText $file
        foreach ($class in $classes) {
            foreach ($m in [regex]::Matches($text, "class\s+(\w*$([regex]::Escape($class)))\b")) { if (-not $declared.Contains($m.Groups[1].Value)) { $declared.Add($m.Groups[1].Value) } }
        }
    }
    $inAssembly = $false
    if ($declared.Count -gt 0) {
        foreach ($assembly in $Assemblies) {
            $bytes = [System.Text.Encoding]::Latin1.GetString([System.IO.File]::ReadAllBytes($assembly))
            if ($declared | Where-Object { $bytes.Contains($_) }) { $inAssembly = $true; break }
        }
    }
    [pscustomobject]@{ Name = $Name; Class = ($classes | Select-Object -First 1); Classes = @($declared); InSource = $declared.Count -gt 0; InAssembly = $inAssembly
        Found = $declared.Count -gt 0 -and $inAssembly; External = $external }
}

# A source file's text, read once per session of the module.
$script:SourceTexts = @{}
$script:Edges = @()
$script:EdgeKey = $null
function Get-SourceText([string] $Path) {
    if (-not $script:SourceTexts.ContainsKey($Path)) { $script:SourceTexts[$Path] = [System.IO.File]::ReadAllText($Path) }
    $script:SourceTexts[$Path]
}

# The classes of the sources that derive, directly or not, from any of the named classes: the ones whose results stand for an abstract class
# or a suite's base class.
function Get-DerivedClasses {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Names, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $SourceFiles)
    $key = "$($SourceFiles.Count)|$($SourceFiles | Select-Object -First 1)"
    if ($script:EdgeKey -ne $key) {
        $script:Edges = @(foreach ($file in $SourceFiles) {
                foreach ($m in [regex]::Matches((Get-SourceText $file), 'class\s+(\w+)(?:<[^>]*>)?(?:\([^)]*\))?\s*:\s*([\w.]+)')) {
                    [pscustomobject]@{ Class = $m.Groups[1].Value; Base = ($m.Groups[2].Value -split '\.')[-1] }
                }
            })
        $script:EdgeKey = $key
    }
    $edges = $script:Edges
    $all = New-Object System.Collections.Generic.HashSet[string]
    $Names | ForEach-Object { [void]$all.Add($_) }
    do {
        $added = 0
        foreach ($edge in $edges) { if ($all.Contains($edge.Base) -and $all.Add($edge.Class)) { $added++ } }
    } while ($added -gt 0)
    @($all)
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

# The results of a candidate's test runs: every TRX file under a folder (the test executables' --report-xunit-trx), one object per test, with
# the short name of its class, its full name and its outcome (Passed, Failed, NotExecuted for a skipped test, or another outcome of TRX).
function Read-TestResults {
    param([Parameter(Mandatory)] [string] $Folder)
    foreach ($file in @(Get-ChildItem -LiteralPath $Folder -Recurse -Filter *.trx -ErrorAction SilentlyContinue)) {
        [xml] $trx = Get-Content -LiteralPath $file.FullName -Raw
        $classes = @{}
        foreach ($method in @($trx.SelectNodes("//*[local-name()='UnitTest']/*[local-name()='TestMethod']"))) {
            $classes[$method.ParentNode.GetAttribute('id')] = $method.GetAttribute('className')
        }
        foreach ($result in @($trx.SelectNodes("//*[local-name()='UnitTestResult']"))) {
            $class = $classes[$result.GetAttribute('testId')] ?? ''
            $reason = $result.SelectSingleNode("*[local-name()='Output']/*[local-name()='StdOut']")
            [pscustomobject]@{ Class = ($class -split '[.+]')[-1]; FullClass = $class; Test = $result.GetAttribute('testName'); Outcome = $result.GetAttribute('outcome'); File = $file.Name
                Reason = if ($reason) { $reason.InnerText.Trim() } else { '' } }
        }
    }
}

# The status of each work package in STATUS.md, by its number: Done, In review, In progress or Not started.
function Get-WorkPackageStatus {
    param([Parameter(Mandatory)] [string] $StatusPath)
    $status = @{}
    foreach ($line in Get-Content -LiteralPath $StatusPath) {
        if ($line -match '^\| (\d+\.\d+) \| [^|]+ \| [^|]+ \| [^|]+ \| (Not started|In progress|In review|Done)\b') { $status[$Matches[1]] = $Matches[2] }
    }
    $status
}

# The pins of the suite's other components (WP-9.7, the prerequisites check): each version a released one, and no package of theirs from a local
# feed. Returns the problems.
function Test-ReleasedPrerequisites {
    param([Parameter(Mandatory)] [string] $Root)
    $props = (Get-Content (Join-Path $Root 'Directory.Build.props') -Raw) + (Get-Content (Join-Path $Root 'Directory.Packages.props') -Raw)
    $pins = [ordered]@{}
    foreach ($m in [regex]::Matches($props, '<(PrismGatewayVersion|PrismWorkflowVersion)[^>]*>([^<]+)</\1>')) { $pins[$m.Groups[1].Value] = $m.Groups[2].Value.Trim() }
    foreach ($m in [regex]::Matches($props, '<PackageVersion Include="(PrismAI\.(?:Gateway|Workflow|RAG)[^"]*)" Version="([^"$]+)"')) { $pins[$m.Groups[1].Value] = $m.Groups[2].Value.Trim() }
    foreach ($name in $pins.Keys) {
        if ($pins[$name] -match '-') { "The prerequisite $name is pinned at $($pins[$name]), a pre-release, not a released version" }
    }
    $config = Join-Path $Root 'nuget.config'
    if (Test-Path -LiteralPath $config) {
        [xml] $xml = Get-Content -LiteralPath $config -Raw
        $sources = @{}
        foreach ($source in @($xml.SelectNodes('/configuration/packageSources/add'))) { $sources[$source.GetAttribute('key')] = $source.GetAttribute('value') }
        foreach ($mapping in @($xml.SelectNodes('/configuration/packageSourceMapping/packageSource'))) {
            $key = $mapping.GetAttribute('key')
            $value = $sources[$key]
            if ($value -and $value -notmatch '^https://') {
                foreach ($pattern in @($mapping.SelectNodes('package') | ForEach-Object { $_.GetAttribute('pattern') }) | Where-Object { $_ -like 'PrismAI.*' -and $_ -notlike 'PrismAI.Agents*' }) {
                    "The packages $pattern come from the local feed '$key' ($value), not from the public feed"
                }
            }
        }
    }
}

# The release check (WP-9.7; design 13, section 13): reads the traceability matrix, STATUS.md, the candidate's test results and the release
# records, and checks every release criterion that a script can: each named proving test exists in the sources and the compiled test assemblies;
# each Must traces to work packages that STATUS.md marks Done; each test a Must names passed in the candidate's results, and no test was skipped;
# each gate or pipeline item of a Must has a record of its result ('Result: passed'), and each review or external item a signed record
# ('Signed: <who>, <date>') in build/release/records, naming the requirement; the prerequisites are released versions from the public feed; the
# matrix and STATUS.md are complete; the documentation's links resolve; the licence and the notices. Writes the report, each criterion with its
# result, and returns the failures.
function Invoke-ReleaseCheck {
    param(
        [Parameter(Mandatory)] [string] $Root,
        [Parameter(Mandatory)] [string] $PlanRoot,
        [string] $ReportPath = (Join-Path $Root 'build/release/release-report.md'),
        [string] $Configuration = 'Debug',
        # The candidate's test results: a folder of TRX files. None given is a failure: a candidate is checked on its own results.
        [string] $Results,
        [string] $RecordsPath = (Join-Path $Root 'build/release/records')
    )
    $failures = New-Object System.Collections.Generic.List[string]
    $report = New-Object System.Text.StringBuilder
    $criteria = New-Object System.Collections.Generic.List[object]
    $check = {
        param([string] $Name, [string[]] $Problems, [string] $Evidence)
        $problems = @($Problems | Where-Object { $_ })
        $criteria.Add([pscustomobject]@{ Name = $Name; Problems = $problems; Evidence = $Evidence })
        $problems | ForEach-Object { $failures.Add($_) }
    }
    $sources = @(Get-ChildItem (Join-Path $Root 'tests'), (Join-Path $Root 'src') -Recurse -Filter *.cs -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } | ForEach-Object FullName)
    $assemblies = @(Get-ChildItem (Join-Path $Root 'tests') -Recurse -Filter 'Prism.Agents*.dll' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "[\\/]bin[\\/]$Configuration[\\/]" } | ForEach-Object FullName | Select-Object -Unique)
    $matrixPath = Join-Path $PlanRoot 'implementation/11-traceability-matrix.md'
    $statusPath = Join-Path $PlanRoot 'implementation/STATUS.md'
    $rows = @(Get-ProvingTests -MatrixPath $matrixPath)
    $musts = @($rows | Where-Object Priority -eq 'Must')

    # 1. Every named proving test exists.
    $names = @($rows | ForEach-Object { $_.Tests } | Select-Object -Unique | Sort-Object)
    $found = @{}
    foreach ($name in $names) { $found[$name] = Find-TestClass -Name $name -SourceFiles $sources -Assemblies $assemblies }
    & $check 'Every proving test the matrix names exists in the sources and the compiled test assemblies' @($names | Where-Object { -not $found[$_].Found -and -not $found[$_].External } | ForEach-Object {
            $name = $_
            $needed = ($rows | Where-Object { $_.Tests -contains $name } | ForEach-Object { "$($_.Requirement) ($($_.Priority))" }) -join ', '
            "The proving test $name is not found (needed by $needed)"
        }) "$($names.Count) test classes and suites named; $(@($names | Where-Object { $found[$_].Found }).Count) found."

    # 2. Every Must traces to work packages that are done.
    $status = Get-WorkPackageStatus -StatusPath $statusPath
    & $check 'Every Must traces to work packages that STATUS.md marks Done' @(foreach ($row in $musts) {
            foreach ($wp in [regex]::Matches($row.WorkPackages, 'WP-(\d+\.\d+)') | ForEach-Object { $_.Groups[1].Value }) {
                if ($status[$wp] -ne 'Done') { "The Must $($row.Requirement) traces to WP-$wp, which STATUS.md marks $($status[$wp] ?? 'with no row')" }
            }
        }) "$($musts.Count) Musts in the matrix."

    # 3. The candidate's tests: each test a Must names passed, and no test was skipped.
    $testProblems = @()
    $evidence = 'No results were given.'
    if (-not $Results -or -not (Test-Path -LiteralPath $Results)) {
        $testProblems += 'No test results of the candidate were given (-Results, a folder of TRX files)'
    } else {
        $outcomes = @(Read-TestResults -Folder $Results)
        $evidence = "$($outcomes.Count) results: $(@($outcomes | Where-Object Outcome -eq 'Passed').Count) passed, $(@($outcomes | Where-Object Outcome -eq 'Failed').Count) failed, $(@($outcomes | Where-Object Outcome -eq 'NotExecuted').Count) skipped."
        if ($outcomes.Count -eq 0) { $testProblems += "The folder $Results holds no test result" }
        # A conformance suite skips a case for a capability the implementation does not declare (design 13, section 6): that is the suite's
        # contract, not a missing prerequisite (exit criterion 3), and the report counts it. Every other skip fails.
        $capability = '^the (provider|host|executor|fixture) (does not declare|declares|is not durable|records no|enforces|gives the highest level) '
        $byCapability = @($outcomes | Where-Object { $_.Outcome -eq 'NotExecuted' -and $_.Reason -match $capability })
        if ($byCapability.Count -gt 0) { $evidence += " $($byCapability.Count) of the skips are a suite's case for a capability its implementation does not declare." }
        foreach ($skipped in @($outcomes | Where-Object { $_.Outcome -eq 'NotExecuted' -and $_.Reason -notmatch $capability })) {
            $testProblems += "The test $($skipped.FullClass).$($skipped.Test) was skipped$(if ($skipped.Reason) { ": $($skipped.Reason)" })"
        }
        foreach ($failed in @($outcomes | Where-Object { $_.Outcome -notin 'Passed', 'NotExecuted' })) { $testProblems += "The test $($failed.FullClass).$($failed.Test) did not pass ($($failed.Outcome))" }
        foreach ($name in @($musts | ForEach-Object { $_.Tests } | Select-Object -Unique)) {
            # A benchmark is judged by the budget run of build.ps1 bench, whose report is a record (section 4), not by a test result.
            if (-not $found[$name].Found -or $name -match 'Benchmark$') { continue }
            # An abstract class's and a suite's cases are reported under the classes that derive from them.
            $classes = Get-DerivedClasses -Names $found[$name].Classes -SourceFiles $sources
            $own = @($outcomes | Where-Object { $classes -contains $_.Class })
            if (-not @($own | Where-Object Outcome -eq 'Passed')) {
                $needed = ($musts | Where-Object { $_.Tests -contains $name } | ForEach-Object Requirement) -join ', '
                $testProblems += "The proving test $name has no passing result in the candidate's results (needed by $needed)"
            }
        }
    }
    & $check "Every test a Must names passed on the candidate, and no test was skipped" $testProblems $evidence

    # 4. The verifications that are not tests: a record of each in build/release/records.
    $records = @(Get-ChildItem -LiteralPath $RecordsPath -File -ErrorAction SilentlyContinue | ForEach-Object { [pscustomobject]@{ Name = $_.Name; Text = Get-Content -LiteralPath $_.FullName -Raw } })
    & $check 'Every gate, pipeline, review and external verification of a Must has its record' @(foreach ($row in $musts) {
            # Another component's suite and a benchmark are verified by a record of their result too.
            $synthesized = foreach ($test in $row.Tests) {
                if (($found[$test].External -or $test -match 'Benchmark$') -and -not @($row.Other | Where-Object { $_.Contains($test) })) { "Pipeline: $test" }
            }
            $items = @($row.Other) + @($synthesized)
            foreach ($item in ($items | Select-Object -Unique)) {
                $pattern = if ($item -match '^(Review|External)\b') { '(?m)^Signed: \S' } else { '(?m)^Result: passed\b' }
                $kind = if ($item -match '^(Review|External)\b') { 'signed record' } else { 'record of its result' }
                $id = [regex]::Escape($row.Requirement)
                if (-not ($records | Where-Object { $_.Text -match "(?<![\w-])$id(?![\w-])" -and $_.Text -match $pattern })) {
                    "The Must $($row.Requirement) has no $kind in build/release/records for '$item'"
                }
            }
        }) "$($records.Count) record(s) in build/release/records."

    # 5. The prerequisites are released versions, from the public feed.
    & $check 'The prerequisites are released versions from the public feed' @(Test-ReleasedPrerequisites -Root $Root) 'The pins of Directory.Build.props and Directory.Packages.props, and nuget.config.'

    # 6. The matrix and STATUS.md are complete, and the documentation's links resolve.
    $docs = @(Get-ChildItem (Join-Path $Root 'docs') -Recurse -Filter *.md -ErrorAction SilentlyContinue | ForEach-Object FullName)
    & $check 'The matrix has a row for every requirement and STATUS.md one for every work package' (@(Test-MatrixRows -RequirementsPath (Join-Path $PlanRoot 'product/requirements/system-requirements.md') -MatrixPath $matrixPath) +
        @(Test-StatusRows -StatusPath $statusPath -ImplementationDirectory (Join-Path $PlanRoot 'implementation'))) 'build.ps1 status.'
    & $check "The documentation's links and code fences hold" @(Test-MarkdownDocuments -Files $docs) "$($docs.Count) pages; the snippets and generated blocks are checked by build.ps1 docs."

    # 7. The licence of every package and the notices.
    $licence = @()
    $props = Get-Content (Join-Path $Root 'Directory.Build.props') -Raw
    if ($props -notmatch '<PackageLicenseExpression>Apache-2\.0</PackageLicenseExpression>') { $licence += 'Directory.Build.props does not declare PackageLicenseExpression Apache-2.0' }
    $licence += @(Get-ChildItem (Join-Path $Root 'src') -Recurse -Filter *.csproj | Where-Object { (Get-Content $_.FullName -Raw) -match '<PackageLicenseExpression>(?!Apache-2\.0)' } |
        ForEach-Object { "$($_.Name) overrides the licence expression" })
    $notices = Join-Path $Root 'THIRD-PARTY-NOTICES.txt'
    if (-not ((Test-Path $notices) -and ((Get-Item $notices).LastWriteTimeUtc -ge (Get-Item (Join-Path $Root 'Directory.Packages.props')).LastWriteTimeUtc))) {
        $licence += 'THIRD-PARTY-NOTICES.txt is missing or older than Directory.Packages.props: run build.ps1 licences'
    }
    & $check 'Every package declares Apache-2.0, and the notices are current' $licence 'Directory.Build.props, the projects, THIRD-PARTY-NOTICES.txt.'

    [void]$report.AppendLine('# Prism-Agents release report').AppendLine()
    [void]$report.AppendLine("Generated by ``build.ps1 release-check`` at commit $(git -C $Root rev-parse --short HEAD 2>$null). The criteria a person checks (the").AppendLine(
        'performance report of the reference deployment, the security review, the platform matrix of the pipeline) are in their signed records.').AppendLine()
    [void]$report.AppendLine('| # | Criterion | Result | Evidence |').AppendLine('|---|---|---|---|')
    $n = 0
    foreach ($criterion in $criteria) {
        $n++
        $result = if ($criterion.Problems.Count -eq 0) { 'passed' } else { "failed ($($criterion.Problems.Count))" }
        [void]$report.AppendLine("| $n | $($criterion.Name) | $result | $($criterion.Evidence) |")
    }
    $n = 0
    foreach ($criterion in $criteria) {
        $n++
        if ($criterion.Problems.Count -eq 0) { continue }
        [void]$report.AppendLine().AppendLine("## $n. $($criterion.Name)").AppendLine()
        $criterion.Problems | Select-Object -First 200 | ForEach-Object { [void]$report.AppendLine("- $_") }
        if ($criterion.Problems.Count -gt 200) { [void]$report.AppendLine("- … and $($criterion.Problems.Count - 200) more") }
    }
    [void]$report.AppendLine().AppendLine('## Verdict').AppendLine()
    if ($failures.Count -eq 0) { [void]$report.AppendLine('Every check passed.') } else { [void]$report.AppendLine("$($failures.Count) check(s) failed.") }
    New-Item -ItemType Directory -Force -Path (Split-Path $ReportPath) | Out-Null
    [System.IO.File]::WriteAllText($ReportPath, ($report.ToString() -replace "`r`n", "`n"))
    return $failures.ToArray()
}

Export-ModuleMember -Function Get-CoverageThresholds, Merge-Coverage, Get-CoverageSummary, Test-CoverageThresholds, Test-CoverageRecorded, Get-ChangedLines,
    Test-ChangedLineCoverage, Test-Licences, Test-MarkdownDocuments, Get-PackageLicence, Get-LicenceFromText, Get-ProvingTests, Find-TestClass, Get-DerivedClasses, Test-StatusRows, Test-MatrixRows, Invoke-ReleaseCheck, Read-TestResults, Get-WorkPackageStatus, Test-ReleasedPrerequisites
