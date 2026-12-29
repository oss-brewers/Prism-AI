# The gates of Prism AI Studio's build (design/Prism-Studio/implementation/00-solution-structure-and-bootstrap.md, section 5; T0.2).
# build.ps1 imports this module; tests/build/*.Tests.ps1 test it (Pester 3: Invoke-Pester tests/build).
# The coverage and licence functions are Prism-Agents' (products/Prism-Agents/build/scripts/Gates.psm1), taken unchanged, except which reports
# the coverage merge takes: those whose measured binaries were built from the current sources (Test-CoverageReportCurrent, below).

Set-StrictMode -Version Latest

# Outside the measure: code that a source generator writes into obj/, and the typed client Kiota writes from openapi/v1.json (T12.1). It is
# the generators' code, tested by their authors, not ours.
$script:ExcludedFiles = @('*/obj/*', '*.g.cs', '*/Prism.Studio.Client/Generated/*')

# The threshold of each project, from build/coverage-thresholds.json: an exact name, else the first matching pattern, else the default.
function Get-CoverageThresholds {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Projects)
    $config = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    $thresholds = @{}
    foreach ($p in $Projects) {
        $rule = $null
        if ($config.projects.PSObject.Properties[$p]) { $rule = $config.projects.$p }
        else {
            foreach ($pattern in $config.patterns.PSObject.Properties) { if ($p -like $pattern.Name) { $rule = $pattern.Value; break } }
        }
        if (-not $rule) { $rule = $config.default }
        $thresholds[$p] = [pscustomobject]@{ Lines = [double] $rule.lines; Branches = [double] $rule.branches }
    }
    return $thresholds
}

# Merges cobertura reports: a line is covered when any report hit it, and its covered branches are the most any report covered.
# Returns package -> file -> line -> [Hit, BranchesCovered, Branches].
function Merge-CoverageReports {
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
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Summary, [Parameter(Mandatory)] [hashtable] $Thresholds)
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

# Whether an SPDX expression is allowed: one of an OR's terms allowed, every one of an AND's (AND binds tighter; brackets are dropped,
# which is exact for the flat expressions npm packages declare).
function Test-LicenceExpression {
    param([string] $Expression, [Parameter(Mandatory)] [string[]] $Allowed)
    if (-not $Expression) { return $false }
    foreach ($alternative in ($Expression -replace '[()]', '' -split '\s+OR\s+')) {
        if (@($alternative -split '\s+AND\s+' | Where-Object { $_.Trim() -notin $Allowed }).Count -eq 0) { return $true }
    }
    $false
}

# The web client's npm packages from its lock file: name, version, licence, and whether only its build and tests use it.
function Get-NpmPackages([Parameter(Mandatory)] [string] $LockFile) {
    $lock = Get-Content $LockFile -Raw | ConvertFrom-Json -AsHashtable
    foreach ($entry in $lock.packages.GetEnumerator()) {
        if (-not $entry.Key) { continue }
        [pscustomobject]@{
            Id      = $entry.Key -replace '^.*node_modules/', ''
            Version = $entry.Value['version']
            Licence = $entry.Value['license']
            Dev     = [bool]$entry.Value['dev']
        }
    }
}

# The npm packages the shipped client carries whose licence is not allowed. A package only the build and the tests use never reaches
# the bundle, and is the business of Test-NpmBuildOnlyLicences.
function Test-NpmLicences {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Packages, [Parameter(Mandatory)] [string[]] $Allowed)
    foreach ($package in @($Packages | Where-Object { -not $_.Dev })) {
        if (-not (Test-LicenceExpression -Expression $package.Licence -Allowed $Allowed)) {
            '{0} {1}: {2}' -f $package.Id, $package.Version, ($package.Licence ?? 'no licence metadata')
        }
    }
}

# The licences of build-only packages that are not allowed, each with the packages carrying it.
function Test-NpmBuildOnlyLicences {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Packages, [Parameter(Mandatory)] [string[]] $Allowed)
    $Packages | Where-Object { $_.Dev -and -not (Test-LicenceExpression -Expression $_.Licence -Allowed $Allowed) } |
        Group-Object { $_.Licence ?? 'no licence metadata' } | Sort-Object Name |
        ForEach-Object { '{0}: {1}' -f $_.Name, (($_.Group.Id | Sort-Object -Unique) -join ', ') }
}

function Assert-NpmLicenceRule {
    param([Parameter(Mandatory)] [string] $Root)
    $policy = Get-Content (Join-Path $Root 'build/licences.allow.json') -Raw | ConvertFrom-Json
    $packages = @(Get-NpmPackages -LockFile (Join-Path $Root 'src/Web/package-lock.json'))
    $problems = @(Test-NpmLicences -Packages $packages -Allowed @($policy.licences))
    if ($problems.Count -gt 0) { throw ("Licences of the web client not on build/licences.allow.json:`n  " + ($problems -join "`n  ")) }
    $shipped = @($packages | Where-Object { -not $_.Dev }).Count
    Write-Host "Licences: $shipped npm package(s) in the web client, every licence allowed."
    $buildOnly = @(Test-NpmBuildOnlyLicences -Packages $packages -Allowed @($policy.licences))
    if ($buildOnly.Count -gt 0) { Write-Host ("Build and test tools only, never in the bundle:`n  " + ($buildOnly -join "`n  ")) }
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

# The source projects of the solution that build by default and hold code: those under src/, without PrismStudioReceiving, with at least
# one C# file of their own. A project that is still empty (a receiving project, the Abstractions before T1.1) has nothing to cover.
function Get-SourceProjects {
    param([Parameter(Mandatory)] [string] $Root)
    Get-ChildItem (Join-Path $Root 'src') -Recurse -Filter *.csproj | Where-Object {
        -not (Select-String -LiteralPath $_.FullName -Pattern '<PrismStudioReceiving>true</PrismStudioReceiving>' -Quiet) -and
        # Moved code that waits in Received/ is never compiled (Directory.Build.targets), so it makes no project a source project.
        @(Get-ChildItem $_.DirectoryName -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|Received)[\\/]' }).Count -gt 0
    } | ForEach-Object { $_.BaseName }
}

# --- Which sources a test run's binaries were built from ---------------------------------------------------------------------------------
# A coverage report counts lines of the sources its binaries were compiled from. Each portable PDB names those sources with a checksum of each
# file's bytes (SHA-256 by default), so a binary is current exactly when every source its PDB names still has that checksum: no file time is
# trusted, a commit that changes no source changes nothing, and a binary built before an edit is told apart from one built after it.
# build.ps1 records, beside each report, the sources of the assemblies the report measured (Write-CoverageSources); the merge keeps a report
# only while those sources are unchanged (Test-CoverageReportCurrent); and a tier run with -NoBuild refuses binaries built from sources that
# have changed since (Get-OutdatedBinaries).

$script:HashAlgorithms = @{ '8829d00f-11b8-4213-878b-770e8597ac16' = 'SHA256'; 'ff1816ec-aa5e-4d10-87f7-6f4963833460' = 'SHA1' }
$script:DocumentCache = @{}
$script:ChecksumCache = @{}

# Every project of the product: its assembly's name (AssemblyName, else the project's) -> the project's folder. The walk skips bin, obj,
# node_modules and hidden folders.
function Get-ProductAssemblies {
    param([Parameter(Mandatory)] [string] $Root)
    $projects = @{}
    $pending = [System.Collections.Generic.Stack[string]]::new()
    foreach ($top in 'src', 'hosts', 'tests', 'samples') { $folder = Join-Path $Root $top; if (Test-Path $folder) { $pending.Push($folder) } }
    while ($pending.Count -gt 0) {
        $folder = $pending.Pop()
        foreach ($file in [System.IO.Directory]::EnumerateFiles($folder, '*.csproj')) {
            $name = [System.IO.Path]::GetFileNameWithoutExtension($file)
            $declared = Select-String -LiteralPath $file -Pattern '<AssemblyName>\s*([^<\s]+)\s*</AssemblyName>' | Select-Object -First 1
            if ($declared) { $name = $declared.Matches[0].Groups[1].Value }
            $projects[$name] = $folder
        }
        foreach ($child in [System.IO.Directory]::EnumerateDirectories($folder)) {
            $leaf = [System.IO.Path]::GetFileName($child)
            if ($leaf -in 'bin', 'obj', 'node_modules' -or $leaf.StartsWith('.')) { continue }
            $pending.Push($child)
        }
    }
    return $projects
}

# The sources a portable PDB names, each with its checksum: Name (as compiled), Algorithm (SHA256 or SHA1), Hash (hexadecimal).
function Get-SymbolDocuments {
    param([Parameter(Mandatory)] [string] $Path)
    $item = Get-Item -LiteralPath $Path
    # The copies of one PDB in the test projects' outputs keep its size and time (a build's copy keeps the file's time): read once.
    $key = "$($item.Name)|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)"
    if ($script:DocumentCache.ContainsKey($key)) { return $script:DocumentCache[$key] }
    Add-Type -AssemblyName System.Reflection.Metadata
    $documents = [System.Collections.Generic.List[object]]::new()
    $stream = [System.IO.File]::OpenRead($item.FullName)
    try {
        $provider = [System.Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($stream)
        try {
            $reader = $provider.GetMetadataReader()
            foreach ($handle in $reader.Documents) {
                $document = $reader.GetDocument($handle)
                $algorithm = $script:HashAlgorithms[$reader.GetGuid($document.HashAlgorithm).ToString()]
                $documents.Add([pscustomobject]@{
                        Name = $reader.GetString($document.Name); Algorithm = $algorithm
                        Hash = if ($algorithm) { [Convert]::ToHexString($reader.GetBlobBytes($document.Hash)) } else { $null }
                    })
            }
        }
        finally { $provider.Dispose() }
    }
    finally { $stream.Dispose() }
    $script:DocumentCache[$key] = $documents.ToArray()
    return $script:DocumentCache[$key]
}

# A file's checksum now, by the algorithm a PDB recorded it with; $null when the file is gone.
function Get-SourceChecksum {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Algorithm)
    $item = [System.IO.FileInfo]::new($Path)
    if (-not $item.Exists) { return $null }
    $key = "$($item.FullName)|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)|$Algorithm"
    if (-not $script:ChecksumCache.ContainsKey($key)) {
        $bytes = [System.IO.File]::ReadAllBytes($item.FullName)
        $hash = if ($Algorithm -eq 'SHA1') { [System.Security.Cryptography.SHA1]::HashData($bytes) } else { [System.Security.Cryptography.SHA256]::HashData($bytes) }
        $script:ChecksumCache[$key] = [Convert]::ToHexString($hash)
    }
    return $script:ChecksumCache[$key]
}

# A source's path as a PDB names it, made a path relative to the product (forward slashes). A deterministic build in CI maps the repository's
# root to /_/ (ContinuousIntegrationBuild); that prefix is the repository, two levels above the product.
function ConvertTo-ProductPath {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name)
    $full = if ($Name -match '^/_\d*/(.*)$') { Join-Path (Join-Path $Root '../..') $Matches[1] } else { $Name }
    return ([System.IO.Path]::GetRelativePath($Root, [System.IO.Path]::GetFullPath($full)) -replace '\\', '/')
}

# The folders a test project's run loads the product's assemblies from: its own output, and the output of each of the product's programs it
# starts as a process (a <program>.runtimeconfig.json beside its own, as a project reference to a host leaves: the end-to-end tier's host,
# migrator and command line).
function Get-TestRunFolders {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $TestProject, [Parameter(Mandatory)] [hashtable] $Assemblies,
        [string] $Configuration = 'Debug', [string] $Framework = 'net11.0')
    $own = Join-Path $Root "tests/$TestProject/bin/$Configuration/$Framework"
    if (-not (Test-Path $own)) { return @() }
    $folders = @($own)
    foreach ($config in Get-ChildItem $own -Filter '*.runtimeconfig.json') {
        $program = $config.Name -replace '\.runtimeconfig\.json$', ''
        if ($program -ne $TestProject -and $Assemblies.ContainsKey($program)) {
            $folder = Join-Path $Assemblies[$program] "bin/$Configuration/$Framework"
            if (Test-Path $folder) { $folders += $folder }
        }
    }
    return $folders
}

# The product's assemblies a test project's run loads, each with the sources its PDB names: assembly -> (product path -> 'ALGORITHM:HASH').
# An assembly found in several folders is taken from the first (the test project's own output). Generated sources (under obj/) are left out:
# they are rewritten by every build (the commit is in the assembly's attributes) and come from the sources that are kept.
function Get-RunBinaries {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $TestProject, [hashtable] $Assemblies,
        [string] $Configuration = 'Debug', [string] $Framework = 'net11.0')
    if (-not $Assemblies) { $Assemblies = Get-ProductAssemblies -Root $Root }
    $binaries = @{}
    foreach ($folder in Get-TestRunFolders -Root $Root -TestProject $TestProject -Assemblies $Assemblies -Configuration $Configuration -Framework $Framework) {
        foreach ($pdb in Get-ChildItem $folder -Filter '*.pdb') {
            $name = $pdb.BaseName
            if (-not $Assemblies.ContainsKey($name) -or $binaries.ContainsKey($name)) { continue }
            $sources = @{}
            foreach ($document in Get-SymbolDocuments -Path $pdb.FullName) {
                $path = ConvertTo-ProductPath -Root $Root -Name $document.Name
                if ($path -match '(^|/)obj/') { continue }
                $sources[$path] = if ($document.Algorithm) { "$($document.Algorithm):$($document.Hash)" } else { 'unknown' }
            }
            $binaries[$name] = $sources
        }
    }
    return $binaries
}

# The sources (product paths) whose checksum now differs from the one recorded, or that are gone. Sources: product path -> 'ALGORITHM:HASH'.
function Get-ChangedSources {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [AllowEmptyCollection()] [hashtable] $Sources)
    foreach ($path in ($Sources.Keys | Sort-Object)) {
        $recorded = $Sources[$path]
        if ($recorded -notmatch '^(SHA256|SHA1):([0-9A-F]+)$') { $path; continue }
        $now = Get-SourceChecksum -Path ([System.IO.Path]::Combine($Root, $path)) -Algorithm $Matches[1]
        if ($now -ne $Matches[2]) { $path }
    }
}

# For each test project, the sources that changed since its binaries were built: test project -> product paths, only for those with any.
# build.ps1 refuses a run with -NoBuild over such binaries: their coverage would count lines that are no longer where the source has them.
function Get-OutdatedBinaries {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string[]] $TestProjects, [string] $Configuration = 'Debug', [string] $Framework = 'net11.0')
    $assemblies = Get-ProductAssemblies -Root $Root
    # Each source is checked once, though most test projects load the same assemblies: the union of what they load, keyed by the checksum
    # recorded as well as the path, since two copies of an assembly may have been built from different states of a file.
    $byProject = [ordered]@{}
    $all = @{}
    foreach ($testProject in $TestProjects) {
        $keys = [System.Collections.Generic.HashSet[string]]::new()
        foreach ($assembly in (Get-RunBinaries -Root $Root -TestProject $testProject -Assemblies $assemblies -Configuration $Configuration -Framework $Framework).Values) {
            foreach ($path in $assembly.Keys) { $key = "$path|$($assembly[$path])"; $all[$key] = @{ $path = $assembly[$path] }; [void] $keys.Add($key) }
        }
        $byProject[$testProject] = $keys
    }
    $changedKeys = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($key in $all.Keys) { if (@(Get-ChangedSources -Root $Root -Sources $all[$key]).Count -gt 0) { [void] $changedKeys.Add($key) } }
    $outdated = [ordered]@{}
    foreach ($entry in $byProject.GetEnumerator()) {
        $changed = @($entry.Value | Where-Object { $changedKeys.Contains($_) } | ForEach-Object { $_.Substring(0, $_.LastIndexOf('|')) } | Sort-Object -Unique)
        if ($changed.Count -gt 0) { $outdated[$entry.Key] = $changed }
    }
    return $outdated
}

# Throws, naming the changed sources, when any test project's binaries were built before a change of their sources.
function Assert-CurrentBinaries {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string[]] $TestProjects, [string] $Configuration = 'Debug', [string] $Framework = 'net11.0')
    $outdated = Get-OutdatedBinaries -Root $Root -TestProjects $TestProjects -Configuration $Configuration -Framework $Framework
    if ($outdated.Count -eq 0) { return }
    $lines = foreach ($entry in $outdated.GetEnumerator()) {
        $shown = @($entry.Value | Select-Object -First 3) -join ', '
        $more = if ($entry.Value.Count -gt 3) { " and $($entry.Value.Count - 3) more" } else { '' }
        "tests/$($entry.Key): built before a change of $shown$more"
    }
    throw ("The binaries are older than the source; run ./build.ps1 build, or leave out -NoBuild:`n  " + ($lines -join "`n  "))
}

# The file beside a report that records the sources of what it measured: <project>.<tier>.cobertura.xml -> <project>.<tier>.sources.json.
function Get-CoverageSourcesPath([Parameter(Mandatory)] [string] $Report) { $Report -replace '\.cobertura\.xml$', '.sources.json' }

# The packages (assemblies) a cobertura report measured.
function Get-ReportPackages {
    param([Parameter(Mandatory)] [string] $Report)
    $text = [System.IO.File]::ReadAllText($Report)
    @([regex]::Matches($text, '<package\b[^>]*?\bname="([^"]*)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
}

# Records beside a report the sources of the product's assemblies it measured, and of the test project itself (a changed test changes what
# runs): Binaries is what Get-RunBinaries read before the run. An assembly the report measured that is not among them is named, unresolved,
# and the merge will not trust the report.
function Write-CoverageSources {
    param([Parameter(Mandatory)] [string] $Report, [Parameter(Mandatory)] [string] $TestProject, [Parameter(Mandatory)] [hashtable] $Binaries,
        [Parameter(Mandatory)] [hashtable] $Assemblies)
    $measured = @(@(Get-ReportPackages -Report $Report | Where-Object { $Assemblies.ContainsKey($_) }) + $TestProject | Sort-Object -Unique)
    $sources = [ordered]@{}
    $unresolved = @()
    foreach ($name in $measured) {
        if (-not $Binaries.ContainsKey($name)) { $unresolved += $name; continue }
        foreach ($path in ($Binaries[$name].Keys | Sort-Object)) { $sources[$path] = $Binaries[$name][$path] }
    }
    $record = [ordered]@{ testProject = $TestProject; assemblies = $measured; unresolved = $unresolved; sources = $sources }
    ConvertTo-Json -InputObject $record -Depth 4 | Set-Content -LiteralPath (Get-CoverageSourcesPath $Report) -Encoding utf8
}

# Why a report cannot be merged, or $null when it can: it was produced from binaries whose sources are all unchanged.
function Test-CoverageReportCurrent {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Report)
    $file = Get-CoverageSourcesPath $Report
    if (-not (Test-Path -LiteralPath $file)) { return 'no record of the sources it measured (written before this build recorded them)' }
    $record = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if (@($record.unresolved).Count -gt 0) { return "no symbols of $(@($record.unresolved) -join ', ') to tell which sources it measured" }
    $sources = @{}
    foreach ($property in $record.sources.PSObject.Properties) { $sources[$property.Name] = [string] $property.Value }
    $changed = @(Get-ChangedSources -Root $Root -Sources $sources)
    if ($changed.Count -eq 0) { return $null }
    $more = if ($changed.Count -gt 3) { " and $($changed.Count - 3) more" } else { '' }
    return "measured binaries built before a change of $(@($changed | Select-Object -First 3) -join ', ')$more"
}

# Merges every cobertura report under TestResults into build/coverage/summary.json, and prints the summary.
function Merge-Coverage {
    param([Parameter(Mandatory)] [string] $Root)
    # A report of binaries built from sources that have changed since would put lines that moved in the merge as uncovered ones: it is left
    # out. A report of a tier whose sources did not change is kept, however old.
    $all = @(Get-ChildItem (Join-Path $Root 'TestResults') -Recurse -Filter '*.cobertura.xml' -ErrorAction SilentlyContinue | Sort-Object FullName)
    $reports = @()
    foreach ($report in $all) {
        $reason = Test-CoverageReportCurrent -Root $Root -Report $report.FullName
        if ($reason) { Write-Host "    left out $($report.Directory.Name)/$($report.Name): $reason" } else { $reports += $report.FullName }
    }
    if ($reports.Count -eq 0) { throw 'No coverage report under TestResults of the current sources: run the test targets first.' }
    $summary = @(Get-CoverageSummary -Merged (Merge-CoverageReports -Reports $reports) | Where-Object { $_.Package -like 'Prism.Studio*' })
    New-Item -ItemType Directory -Force -Path (Join-Path $Root 'build/coverage') | Out-Null
    ConvertTo-Json -InputObject $summary -Depth 4 | Set-Content (Join-Path $Root 'build/coverage/summary.json') -Encoding utf8
    $summary | Format-Table Package, @{ n = 'Lines'; e = { '{0:P1}' -f $_.Rate } }, @{ n = 'Branches'; e = { '{0:P1}' -f $_.BranchRate } } | Out-Host
}

# Fails when a source project is under its threshold, or has no coverage recorded at all.
function Assert-CoverageGate {
    param([Parameter(Mandatory)] [string] $Root)
    $file = Join-Path $Root 'build/coverage/summary.json'
    if (-not (Test-Path $file)) { throw 'No build/coverage/summary.json: run ./build.ps1 coverage first.' }
    $summary = @(Get-Content $file -Raw | ConvertFrom-Json)
    $thresholds = Get-CoverageThresholds -Path (Join-Path $Root 'build/coverage-thresholds.json') -Projects @(Get-SourceProjects -Root $Root)
    $problems = @(Test-CoverageThresholds -Summary $summary -Thresholds $thresholds) + @(Test-CoverageRecorded -Summary $summary -Thresholds $thresholds)
    if ($problems.Count -gt 0) { throw ("Coverage gate:`n  " + ($problems -join "`n  ")) }
    Write-Host "Coverage gate: $($thresholds.Count) project(s) at or above their thresholds."
}

# Every package of the restore graph, direct and transitive: Id, Version, and the projects that use it.
function Get-ResolvedPackages {
    param([Parameter(Mandatory)] [string] $Solution)
    $listing = dotnet list $Solution package --include-transitive --format json
    if ($LASTEXITCODE -ne 0) { throw 'dotnet list package failed' }
    $seen = @{}
    foreach ($project in ($listing | ConvertFrom-Json).projects) {
        foreach ($framework in @($project.PSObject.Properties['frameworks'] ? $project.frameworks : @())) {
            foreach ($pkg in @($framework.PSObject.Properties['topLevelPackages'] ? $framework.topLevelPackages : @()) + @($framework.PSObject.Properties['transitivePackages'] ? $framework.transitivePackages : @())) {
                $key = "$($pkg.id)/$($pkg.resolvedVersion)"
                if (-not $seen.ContainsKey($key)) { $seen[$key] = [pscustomobject]@{ Id = $pkg.id; Version = $pkg.resolvedVersion; Projects = New-Object System.Collections.Generic.List[string] } }
                $seen[$key].Projects.Add($project.path)
            }
        }
    }
    return @($seen.Values | Sort-Object Id, Version)
}

# The packages whose version is a pre-release and whose id is not on the allow-list (one id or pattern a line; '#' starts a comment).
function Test-PrereleasePackages {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Packages, [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Allowed)
    foreach ($package in $Packages) {
        if ($package.Version -notmatch '-') { continue }
        if ($Allowed | Where-Object { $package.Id -like $_ }) { continue }
        '{0} {1} is a pre-release and is not on build/prerelease.allow.txt' -f $package.Id, $package.Version
    }
}

function Read-AllowList([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    @(Get-Content -LiteralPath $Path | ForEach-Object { ($_ -replace '#.*$', '').Trim() } | Where-Object { $_ })
}

function Assert-PrereleaseRule {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Solution)
    $problems = @(Test-PrereleasePackages -Packages (Get-ResolvedPackages -Solution $Solution) -Allowed (Read-AllowList (Join-Path $Root 'build/prerelease.allow.txt')))
    if ($problems.Count -gt 0) { throw ("Pre-release packages:`n  " + ($problems -join "`n  ")) }
}

function Assert-LicenceRule {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Solution)
    $policy = Get-Content (Join-Path $Root 'build/licences.allow.json') -Raw | ConvertFrom-Json
    $packagesRoot = $env:NUGET_PACKAGES ?? (Join-Path $HOME '.nuget/packages')
    $packages = @(Get-ResolvedPackages -Solution $Solution | Where-Object { $_.Id -notlike 'PrismAI.*' } | ForEach-Object {
            $_ | Add-Member -NotePropertyName Licence -NotePropertyValue (Get-PackageLicence -Id $_.Id -Version $_.Version -PackagesRoot $packagesRoot) -PassThru
        })
    $problems = @(Test-Licences -Packages $packages -Allowed @($policy.licences) -TestOnly @($policy.testOnly | ForEach-Object { $_.id }))
    if ($problems.Count -gt 0) { throw ("Licences not on build/licences.allow.json:`n  " + ($problems -join "`n  ")) }
    Write-Host "Licences: $($packages.Count) third-party package(s), every licence allowed."
}

function Write-Notices {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Solution, [string] $Path = (Join-Path $Root 'THIRD-PARTY-NOTICES.txt'))
    $packagesRoot = $env:NUGET_PACKAGES ?? (Join-Path $HOME '.nuget/packages')
    $lines = @('Third-party components of Prism AI Studio, generated by ./build.ps1 notices from the resolved package graph.', '')
    foreach ($p in (Get-ResolvedPackages -Solution $Solution | Where-Object { $_.Id -notlike 'PrismAI.*' -and @($_.Projects | Where-Object { $_ -notmatch '[\\/]tests[\\/]' }).Count -gt 0 })) {
        $lines += '{0} {1}: {2}' -f $p.Id, $p.Version, ((Get-PackageLicence -Id $p.Id -Version $p.Version -PackagesRoot $packagesRoot) ?? 'see the package')
    }
    # The web client's bundle (T12.4): the npm packages it ships, from its lock file; those only the build and the tests use are left out.
    $lock = Join-Path $Root 'src/Web/package-lock.json'
    if (Test-Path $lock) {
        $lines += '', 'The web client (src/Web), from its lock file:'
        foreach ($p in (Get-NpmPackages -LockFile $lock | Where-Object { -not $_.Dev } | Sort-Object Id, Version -Unique)) {
            $lines += '{0} {1}: {2}' -f $p.Id, $p.Version, ($p.Licence ?? 'see the package')
        }
    }
    $lines | Set-Content $Path -Encoding utf8
}

function Assert-NoVulnerablePackage {
    param([Parameter(Mandatory)] [string] $Solution)
    $listing = dotnet list $Solution package --vulnerable --include-transitive --format json
    if ($LASTEXITCODE -ne 0) { throw 'dotnet list package --vulnerable failed' }
    $found = @()
    foreach ($project in ($listing | ConvertFrom-Json).projects) {
        foreach ($framework in @($project.PSObject.Properties['frameworks'] ? $project.frameworks : @())) {
            foreach ($pkg in @($framework.PSObject.Properties['topLevelPackages'] ? $framework.topLevelPackages : @()) + @($framework.PSObject.Properties['transitivePackages'] ? $framework.transitivePackages : @())) {
                foreach ($v in @($pkg.vulnerabilities)) { if ($v.severity -in 'High', 'Critical') { $found += "$($pkg.id) $($pkg.resolvedVersion): $($v.severity) $($v.advisoryurl)" } }
            }
        }
    }
    $found = @($found | Sort-Object -Unique)
    if ($found.Count -gt 0) { throw ("Vulnerable packages:`n  " + ($found -join "`n  ")) }
}

# Patterns of credentials that must never be committed (STU-SEC-3): Studio's own key prefixes (L08, section 1.2) and common providers'.
$script:SecretPatterns = @(
    @{ Name = 'Studio API key'; Pattern = 'psk_[A-Za-z0-9]{8}_[A-Za-z0-9]{24,}' },
    @{ Name = 'Studio embed token'; Pattern = 'pet_[A-Za-z0-9]{8}_[A-Za-z0-9]{24,}' },
    @{ Name = 'private key'; Pattern = '-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----' },
    @{ Name = 'AWS access key'; Pattern = 'AKIA[0-9A-Z]{16}' },
    @{ Name = 'OpenAI-style key'; Pattern = 'sk-[A-Za-z0-9]{32,}' },
    @{ Name = 'GitHub token'; Pattern = 'gh[pousr]_[A-Za-z0-9]{36,}' }
)

# The lines of the given files that look like a credential. A line holding 'secret-scan: fixture' is a deliberate test value.
function Test-Secrets {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Files)
    foreach ($file in $Files) {
        $number = 0
        foreach ($line in [System.IO.File]::ReadLines($file)) {
            $number++
            if ($line -match 'secret-scan: fixture') { continue }
            foreach ($p in $script:SecretPatterns) { if ($line -match $p.Pattern) { "${file}:${number}: looks like a $($p.Name)" } }
        }
    }
}

function Assert-NoSecret {
    param([Parameter(Mandatory)] [string] $Root)
    $files = @(git -C $Root ls-files --cached --others --exclude-standard | Where-Object { $_ -notmatch '\.(png|jpg|ico|nupkg|snupkg|dll|exe|woff2?)$' } | ForEach-Object { Join-Path $Root $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
    $problems = @(Test-Secrets -Files $files)
    if ($problems.Count -gt 0) { throw ("Possible secrets:`n  " + ($problems -join "`n  ")) }
    Write-Host "Secrets: $($files.Count) file(s) scanned, none found."
}

Export-ModuleMember -Function *
