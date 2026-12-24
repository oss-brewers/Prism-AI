# Release engineering of Prism-Agents (design/Prism-Agents/implementation/10-phase-9-release.md, WP-9.6): versions from tags, the API
# baseline moved from unshipped to shipped, packing that is reproducible from the tag, the package content and the notices in it, a
# throw-away consumer that restores the packages from a folder, a bill of materials for each package, the licence and vulnerability gates
# on the graph a consumer gets, the release notes and a record of how the artefacts were built. Signing is deferred by the owner's decision
# (2026-12-23): Test-PackageSignatures reports what is unsigned and fails only when signatures are required.
# build.ps1 imports this module; build/tests/Release.Tests.ps1 and PackageContent.Tests.ps1 test it (Pester 3).

Set-StrictMode -Version Latest
# The licence helpers (Get-PackageLicence, Test-Licences) of the gates.
Import-Module (Join-Path $PSScriptRoot 'Gates.psm1')

$script:TagPrefix = 'agents-v'
$script:SemVerPattern = '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-((?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*))?$'
$script:NullableHeader = '#nullable enable'

# ---------------------------------------------------------------- versions

# Whether a string is a semantic version 2.0 without build metadata (a package version as NuGet normalises it).
function Test-SemVer([string] $Version) { return [bool]($Version -match $script:SemVerPattern) }

# The version a release tag names: agents-v<semver>.
function Get-ReleaseVersionFromTag {
    param([Parameter(Mandatory)] [string] $Tag)
    $name = $Tag -replace '^refs/tags/', ''
    if (-not $name.StartsWith($script:TagPrefix, [StringComparison]::Ordinal)) { throw "The tag $Tag is not $($script:TagPrefix)<version>." }
    $version = $name.Substring($script:TagPrefix.Length)
    if (-not (Test-SemVer $version)) { throw "The tag $Tag does not name a semantic version: $($script:TagPrefix)<major>.<minor>.<patch>[-<pre-release>]." }
    return $version
}

# Semantic-version precedence (semver.org, section 11): -1, 0 or 1.
function Compare-SemVer {
    param([Parameter(Mandatory)] [string] $Left, [Parameter(Mandatory)] [string] $Right)
    foreach ($v in $Left, $Right) { if (-not (Test-SemVer $v)) { throw "$v is not a semantic version." } }
    $l = [regex]::Match($Left, $script:SemVerPattern); $r = [regex]::Match($Right, $script:SemVerPattern)
    foreach ($i in 1..3) {
        $a = [bigint]::Parse($l.Groups[$i].Value); $b = [bigint]::Parse($r.Groups[$i].Value)
        if ($a -ne $b) { return $(if ($a -lt $b) { -1 } else { 1 }) }
    }
    $lp = $l.Groups[4].Value; $rp = $r.Groups[4].Value
    if ($lp -eq $rp) { return 0 }
    if (-not $lp) { return 1 }
    if (-not $rp) { return -1 }
    $la = $lp.Split('.'); $ra = $rp.Split('.')
    for ($i = 0; $i -lt [Math]::Min($la.Count, $ra.Count); $i++) {
        $x = $la[$i]; $y = $ra[$i]
        $xn = $x -match '^\d+$'; $yn = $y -match '^\d+$'
        if ($xn -and $yn) { $c = [bigint]::Compare([bigint]::Parse($x), [bigint]::Parse($y)) }
        elseif ($xn) { $c = -1 } elseif ($yn) { $c = 1 }
        else { $c = [string]::CompareOrdinal($x, $y) }
        if ($c -ne 0) { return $(if ($c -lt 0) { -1 } else { 1 }) }
    }
    return $(if ($la.Count -lt $ra.Count) { -1 } elseif ($la.Count -gt $ra.Count) { 1 } else { 0 })
}

# The release before a version: the highest version among the release tags that is lower than it, or $null for the first release.
function Get-PreviousRelease {
    param([Parameter(Mandatory)] [string] $Version, [AllowEmptyCollection()] [string[]] $Tags = @())
    $previous = $null
    foreach ($tag in $Tags) {
        $name = $tag -replace '^refs/tags/', ''
        if (-not $name.StartsWith($script:TagPrefix, [StringComparison]::Ordinal)) { continue }
        $v = $name.Substring($script:TagPrefix.Length)
        if (-not (Test-SemVer $v) -or (Compare-SemVer $v $Version) -ge 0) { continue }
        if ($null -eq $previous -or (Compare-SemVer $v $previous) -gt 0) { $previous = $v }
    }
    return $previous
}

# The entries of a PublicAPI file, without the nullable header, blank lines and comments.
function Get-ApiEntries([AllowEmptyCollection()] [string[]] $Lines) {
    @($Lines | Where-Object { $_ -and $_.Trim() -and $_.Trim() -ne $script:NullableHeader -and -not $_.TrimStart().StartsWith('//') } | ForEach-Object { $_.TrimEnd() })
}

# The public API that the previous release shipped and this one no longer has: gone from Shipped without being listed there again, or
# marked *REMOVED* in Unshipped. Each is a breaking change.
function Get-RemovedApi {
    param([AllowEmptyCollection()] [string[]] $PreviousShipped = @(), [AllowEmptyCollection()] [string[]] $Shipped = @(), [AllowEmptyCollection()] [string[]] $Unshipped = @())
    $unshippedEntries = @(Get-ApiEntries $Unshipped)
    $removed = @($unshippedEntries | Where-Object { $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) } | ForEach-Object { $_.Substring(9) })
    $current = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in @(Get-ApiEntries $Shipped) + @($unshippedEntries | Where-Object { -not $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) })) { [void]$current.Add($entry) }
    foreach ($entry in $removed) { [void]$current.Remove($entry) }
    @(Get-ApiEntries $PreviousShipped | Where-Object { -not $current.Contains($_) } | Sort-Object -Unique)
}

# What a release version must satisfy (WP-9.6, versioning): a semantic version, above the previous release; a breaking change needs a
# major version (a minor one below 1.0, as semantic versioning allows); a stable version has moved its API to Shipped (build.ps1 api-ship).
function Test-ReleaseVersion {
    param(
        [Parameter(Mandatory)] [string] $Version,
        [string] $PreviousVersion,
        [AllowEmptyCollection()] [string[]] $RemovedApi = @(),
        [AllowEmptyCollection()] [string[]] $UnshippedApi = @()
    )
    if (-not (Test-SemVer $Version)) { return @("$Version is not a semantic version (<major>.<minor>.<patch>[-<pre-release>]).") }
    $problems = @()
    if ($PreviousVersion) {
        if ((Compare-SemVer $Version $PreviousVersion) -le 0) { $problems += "$Version is not above the previous release $PreviousVersion." }
        elseif ($RemovedApi.Count -gt 0) {
            $new = [regex]::Match($Version, $script:SemVerPattern); $old = [regex]::Match($PreviousVersion, $script:SemVerPattern)
            $newMajor = [int]$new.Groups[1].Value; $oldMajor = [int]$old.Groups[1].Value
            $allowed = ($newMajor -gt $oldMajor) -or ($oldMajor -eq 0 -and $newMajor -eq 0 -and [int]$new.Groups[2].Value -gt [int]$old.Groups[2].Value)
            if (-not $allowed) {
                $problems += "$Version removes $($RemovedApi.Count) public member(s) that $PreviousVersion shipped, a breaking change that needs a new major version: " + (($RemovedApi | Select-Object -First 10) -join '; ')
            }
        }
    }
    if ($Version -notmatch '-' -and $UnshippedApi.Count -gt 0) {
        $problems += "$Version is a stable version, but $($UnshippedApi.Count) public-API entr$(if ($UnshippedApi.Count -eq 1) { 'y is' } else { 'ies are' }) still in PublicAPI.Unshipped.txt: run build.ps1 api-ship and commit the result before tagging."
    }
    return $problems
}

# The baseline after a release (WP-9.6): every unshipped entry moves to Shipped, a *REMOVED* entry takes its member out of Shipped, and
# Unshipped keeps only its nullable header.
function Get-ShippedApi {
    param([AllowEmptyCollection()] [string[]] $Shipped = @(), [AllowEmptyCollection()] [string[]] $Unshipped = @())
    $entries = [System.Collections.Generic.List[string]]::new()
    foreach ($e in Get-ApiEntries $Shipped) { if (-not $entries.Contains($e)) { $entries.Add($e) } }
    foreach ($e in Get-ApiEntries $Unshipped) {
        if ($e.StartsWith('*REMOVED*', [StringComparison]::Ordinal)) { [void]$entries.Remove($e.Substring(9)) }
        elseif (-not $entries.Contains($e)) { $entries.Add($e) }
    }
    $sorted = [string[]]$entries.ToArray(); [Array]::Sort($sorted, [StringComparer]::Ordinal)
    $header = @(if (($Shipped + $Unshipped) -contains $script:NullableHeader) { $script:NullableHeader })
    [pscustomobject]@{ Shipped = @($header + $sorted); Unshipped = @($header) }
}

# The checks of a release version against the repository: the previous release tag, its shipped API, and today's baseline.
function Get-ReleaseVersionProblems {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Version, [Parameter(Mandatory)] [string[]] $Projects)
    $tags = @(git -C $Root tag --list "$($script:TagPrefix)*" 2>$null)
    $previous = Get-PreviousRelease -Version $Version -Tags $tags
    $removed = @(); $unshipped = @()
    $prefix = (git -C $Root rev-parse --show-prefix 2>$null)
    foreach ($name in $Projects) {
        $dir = Join-Path $Root "src/$name"
        $shippedLines = @(Get-Content (Join-Path $dir 'PublicAPI.Shipped.txt') -ErrorAction SilentlyContinue)
        $unshippedLines = @(Get-Content (Join-Path $dir 'PublicAPI.Unshipped.txt') -ErrorAction SilentlyContinue)
        $unshipped += @(Get-ApiEntries $unshippedLines | ForEach-Object { "${name}: $_" })
        if ($previous) {
            $old = @(git -C $Root show "$($script:TagPrefix)$($previous):$($prefix)src/$name/PublicAPI.Shipped.txt" 2>$null)
            $removed += @(Get-RemovedApi -PreviousShipped $old -Shipped $shippedLines -Unshipped $unshippedLines | ForEach-Object { "${name}: $_" })
        }
    }
    [pscustomobject]@{ Previous = $previous; Problems = @(Test-ReleaseVersion -Version $Version -PreviousVersion $previous -RemovedApi $removed -UnshippedApi $unshipped); Unshipped = $unshipped.Count }
}

# The projects a release of version 1.0 packs (WP-9.6, WP-7.5): every packable project but the previews that build/dependency-rules.json
# names (design 01, section 3, rule 4). A preview is versioned apart and builds from a solution filter of its own.
function Select-ReleaseProjects {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Packable, [Parameter(Mandatory)] [string] $Rules)
    $doc = $Rules | ConvertFrom-Json
    $previews = @(if ($doc.PSObject.Properties['previews'] -and $doc.previews.PSObject.Properties['projects']) { $doc.previews.projects })
    @($Packable | Where-Object { $_ -notin $previews })
}

# ---------------------------------------------------------------- packages

# Rewrites a zip archive (a .nupkg or .snupkg) with every entry stamped with one time, in the same order and with the same content, so that
# two packs of one commit are byte-identical: NuGet stamps entries with the time of the pack and the files' own times (WP-9.6).
function Set-ZipTimestamp {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [DateTimeOffset] $Timestamp)
    Add-Type -AssemblyName System.IO.Compression
    # A zip time is a DOS time, two-second resolution, from 1980; written as the clock time of the offset given, so UTC everywhere.
    $stamp = [DateTimeOffset]::new([DateTime]::SpecifyKind($Timestamp.UtcDateTime, [DateTimeKind]::Unspecified), [TimeSpan]::Zero)
    if ($stamp.Year -lt 1980) { $stamp = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero) }
    $stamp = $stamp.AddSeconds(-($stamp.Second % 2)).AddTicks(-($stamp.Ticks % [TimeSpan]::TicksPerSecond))
    $entries = [System.Collections.Generic.List[object]]::new()
    $source = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    try {
        foreach ($e in $source.Entries) {
            $stream = $e.Open(); $buffer = [System.IO.MemoryStream]::new()
            try { $stream.CopyTo($buffer) } finally { $stream.Dispose() }
            $entries.Add([pscustomobject]@{ Name = $e.FullName; Bytes = $buffer.ToArray() })
        }
    }
    finally { $source.Dispose() }
    $temp = "$Path.tmp"
    $file = [System.IO.File]::Create($temp)
    try {
        $zip = [System.IO.Compression.ZipArchive]::new($file, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($e in $entries) {
                $entry = $zip.CreateEntry($e.Name, [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $stamp
                $out = $entry.Open()
                try { $out.Write($e.Bytes, 0, $e.Bytes.Length) } finally { $out.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $file.Dispose() }
    Move-Item -LiteralPath $temp -Destination $Path -Force
}

# The names of the entries of a package.
function Get-PackageEntries {
    param([Parameter(Mandatory)] [string] $Path)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    try { @($zip.Entries | ForEach-Object FullName) } finally { $zip.Dispose() }
}

# The text of one entry of a package, or $null.
function Get-PackageEntryText {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Entry)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    try {
        $e = $zip.GetEntry($Entry)
        if (-not $e) { return $null }
        $reader = [System.IO.StreamReader]::new($e.Open())
        try { $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    finally { $zip.Dispose() }
}

# The id and version of a package file, from its nuspec.
function Get-PackageIdentity {
    param([Parameter(Mandatory)] [string] $Path)
    $nuspecName = Get-PackageEntries -Path $Path | Where-Object { $_ -notmatch '/' -and $_ -like '*.nuspec' } | Select-Object -First 1
    if (-not $nuspecName) { throw "$Path has no nuspec." }
    [xml] $nuspec = Get-PackageEntryText -Path $Path -Entry $nuspecName
    $m = $nuspec.package.metadata
    [pscustomobject]@{ Id = $m.id; Version = $m.version; Nuspec = $nuspec }
}

# Whether a package is a .NET tool (its nuspec's package type DotnetTool): installed with dotnet tool install, never referenced by a project.
function Test-ToolPackage {
    param([Parameter(Mandatory)] [string] $Path)
    $types = (Get-PackageIdentity -Path $Path).Nuspec.package.metadata.SelectNodes("*[local-name()='packageTypes']/*[local-name()='packageType']")
    return [bool]@($types | Where-Object { $_.GetAttribute('name') -eq 'DotnetTool' }).Count
}

# The packages a .NET tool runs with, from the deps.json it carries: the third-party ones at their versions, and those of Prism-Agents (its
# project references, under their package ids) at the tool's own version. What a consumer referencing them restores is the tool's graph.
function Get-ToolDependencies {
    param([Parameter(Mandatory)] [string] $Path, [string] $Framework = 'net11.0')
    $identity = Get-PackageIdentity -Path $Path
    $deps = Get-PackageEntries -Path $Path | Where-Object { $_ -like "tools/$Framework/any/*.deps.json" } | Select-Object -First 1
    if (-not $deps) { throw "$(Split-Path $Path -Leaf) is a tool without a deps.json." }
    $json = (Get-PackageEntryText -Path $Path -Entry $deps).TrimStart([char]0xFEFF) | ConvertFrom-Json -AsHashtable
    $own = [System.IO.Path]::GetFileName($deps) -replace '\.deps\.json$', ''
    @(foreach ($key in $json.libraries.Keys) {
            $id, $version = $key.Split('/', 2)
            $type = $json.libraries[$key].type
            if ($type -eq 'package') { [pscustomobject]@{ Id = $id; Version = $version } }
            elseif ($type -eq 'project' -and $id -ne $own -and $id -like 'PrismAI.*') { [pscustomobject]@{ Id = $id; Version = $identity.Version } }
        }) | Sort-Object Id
}

# What a package holds that it should not, and what it lacks (WP-9.6, PackageContentTests): a .nupkg has its assembly, its documentation
# file, its README and the notices (LICENSE, NOTICE, THIRD-PARTY-NOTICES.txt) and nothing else but NuGet's own parts; it declares Apache-2.0,
# its README and the commit it was built from. A .snupkg has the assembly's symbols and nothing else. Returns the problems.
function Test-PackageContent {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $AssemblyName,
        [string] $Framework = 'net11.0',
        # The current THIRD-PARTY-NOTICES.txt: the package must hold this text.
        [string] $Notices,
        [switch] $RequireLicenceFile
    )
    $problems = @()
    $name = Split-Path $Path -Leaf
    $entries = @(Get-PackageEntries -Path $Path)
    $nuget = @('[Content_Types].xml', '_rels/.rels')
    $isNuGetPart = { param($e) $e -in $nuget -or $e -match '^package/services/metadata/core-properties/[^/]+\.psmdcp$' -or ($e -notmatch '/' -and $e -like '*.nuspec') -or $e -eq '.signature.p7s' }
    # A .NET tool (the command-line tool, PackAsTool) carries its program and every assembly it runs with under tools/<framework>/any/, and
    # its symbol package the symbols of the assemblies of Prism-Agents among them.
    $tool = "tools/$Framework/any/"
    $isTool = if ($name -like '*.snupkg') { [bool]@($entries | Where-Object { $_.StartsWith($tool, [StringComparison]::Ordinal) }).Count } else { Test-ToolPackage -Path $Path }
    $inTool = { param($e) $isTool -and $e.StartsWith($tool, [StringComparison]::Ordinal) -and ($name -notlike '*.snupkg' -or $e -like '*.pdb') }
    if ($name -like '*.snupkg') {
        $expected = @(if ($isTool) { "$tool$AssemblyName.pdb" } else { "lib/$Framework/$AssemblyName.pdb" })
    }
    elseif ($isTool) {
        $expected = @("$tool$AssemblyName.dll", "$tool$AssemblyName.deps.json", "${tool}DotnetToolSettings.xml", 'README.md', 'NOTICE', 'THIRD-PARTY-NOTICES.txt') + @(if ($RequireLicenceFile) { 'LICENSE' })
    }
    else {
        $expected = @("lib/$Framework/$AssemblyName.dll", "lib/$Framework/$AssemblyName.xml", 'README.md', 'NOTICE', 'THIRD-PARTY-NOTICES.txt') + @(if ($RequireLicenceFile) { 'LICENSE' })
    }
    $allowed = $expected + @(if ($name -notlike '*.snupkg') { 'LICENSE' })
    foreach ($e in $expected) { if ($e -notin $entries) { $problems += "${name}: lacks $e" } }
    foreach ($e in $entries) { if (-not (& $isNuGetPart $e) -and $e -notin $allowed -and -not (& $inTool $e)) { $problems += "${name}: holds $e, which a package of Prism-Agents should not" } }
    if ($name -like '*.snupkg') { return $problems }
    $identity = Get-PackageIdentity -Path $Path
    $m = $identity.Nuspec.package.metadata
    $licence = $m.SelectSingleNode("*[local-name()='license']")
    if (-not $licence -or $licence.GetAttribute('type') -ne 'expression' -or $licence.InnerText.Trim() -ne 'Apache-2.0') { $problems += "${name}: does not declare the licence expression Apache-2.0" }
    $readme = $m.SelectSingleNode("*[local-name()='readme']")
    if (-not $readme -or $readme.InnerText.Trim() -ne 'README.md') { $problems += "${name}: does not declare README.md as its readme" }
    $repository = $m.SelectSingleNode("*[local-name()='repository']")
    if (-not $repository -or -not $repository.GetAttribute('commit')) { $problems += "${name}: names no repository commit (Source Link)" }
    $description = $m.SelectSingleNode("*[local-name()='description']")
    if (-not $description -or -not $description.InnerText.Trim() -or $description.InnerText.Trim() -eq 'Package Description') { $problems += "${name}: has no description" }
    if ($PSBoundParameters.ContainsKey('Notices') -and 'THIRD-PARTY-NOTICES.txt' -in $entries) {
        $packed = Get-PackageEntryText -Path $Path -Entry 'THIRD-PARTY-NOTICES.txt'
        if (($packed -replace "`r`n", "`n") -ne ($Notices -replace "`r`n", "`n")) { $problems += "${name}: its THIRD-PARTY-NOTICES.txt is not the current one (run build.ps1 licences, then pack)" }
    }
    return $problems
}

# The third-party packages of a graph that the notices do not list with their version.
function Test-NoticesCover {
    param([AllowEmptyCollection()] [string[]] $Notices = @(), [AllowEmptyCollection()] [object[]] $Packages = @())
    $listed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in $Notices) { if ($line -match '^(\S+) (\S+) - ') { [void]$listed.Add("$($Matches[1]) $($Matches[2])") } }
    @($Packages | Where-Object { $_.Id -notlike 'PrismAI.*' -and -not $listed.Contains("$($_.Id) $($_.Version)") } | ForEach-Object { "$($_.Id) $($_.Version) is not in THIRD-PARTY-NOTICES.txt" })
}

# Whether a package carries a NuGet signature.
function Test-PackageSigned {
    param([Parameter(Mandatory)] [string] $Path)
    return '.signature.p7s' -in @(Get-PackageEntries -Path $Path)
}

# The packages that are not signed. Signing is deferred (the owner's decision of 2026-12-23): until it arrives the release reports the
# unsigned packages, and only a step that requires signatures, such as publishing, fails on them.
function Test-PackageSignatures {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Paths, [switch] $Required)
    $unsigned = @($Paths | Where-Object { -not (Test-PackageSigned -Path $_) } | ForEach-Object { Split-Path $_ -Leaf })
    [pscustomobject]@{ Unsigned = $unsigned; Passed = (-not $Required) -or $unsigned.Count -eq 0 }
}

# The files of two folders of packages that differ, by name and SHA-256: two packs of one commit must be byte-identical (WP-9.6).
function Compare-PackageFolders {
    param([Parameter(Mandatory)] [string] $First, [Parameter(Mandatory)] [string] $Second)
    $a = @{}; Get-ChildItem $First -File | Where-Object { $_.Extension -in '.nupkg', '.snupkg' } | ForEach-Object { $a[$_.Name] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    $b = @{}; Get-ChildItem $Second -File | Where-Object { $_.Extension -in '.nupkg', '.snupkg' } | ForEach-Object { $b[$_.Name] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    $differences = @()
    foreach ($n in @($a.Keys + $b.Keys | Sort-Object -Unique)) {
        if (-not $a.ContainsKey($n)) { $differences += "$n is only in the second pack" }
        elseif (-not $b.ContainsKey($n)) { $differences += "$n is only in the first pack" }
        elseif ($a[$n] -ne $b[$n]) { $differences += "$n differs: $($a[$n].Substring(0, 12)) and $($b[$n].Substring(0, 12))" }
    }
    [pscustomobject]@{ Count = $a.Count; Differences = $differences }
}

# ---------------------------------------------------------------- the graph a consumer gets

# The packages of a `dotnet list package --include-transitive --format json` listing, each with the projects that use it.
function ConvertFrom-PackageListing {
    param([Parameter(Mandatory)] [string] $Json, [string] $Root = (Get-Location).Path)
    $seen = [ordered]@{}
    foreach ($p in ($Json | ConvertFrom-Json).projects) {
        foreach ($f in @($p.PSObject.Properties['frameworks'] ? $p.frameworks : @())) {
            $all = @(); foreach ($kind in 'topLevelPackages', 'transitivePackages') { if ($f.PSObject.Properties[$kind]) { $all += $f.$kind } }
            foreach ($pkg in $all) {
                $key = "$($pkg.id)/$($pkg.resolvedVersion)"
                if (-not $seen.Contains($key)) { $seen[$key] = [pscustomobject]@{ Id = $pkg.id; Version = $pkg.resolvedVersion; Licence = $null; Projects = [System.Collections.Generic.List[string]]::new() } }
                $seen[$key].Projects.Add([System.IO.Path]::GetRelativePath($Root, $p.path))
            }
        }
    }
    @($seen.Values)
}

# The vulnerabilities of a `dotnet list package --vulnerable --include-transitive --format json` listing.
function ConvertFrom-VulnerabilityListing {
    param([Parameter(Mandatory)] [string] $Json)
    $found = @()
    foreach ($p in ($Json | ConvertFrom-Json).projects) {
        if (-not $p.PSObject.Properties['frameworks']) { continue }
        foreach ($f in $p.frameworks) {
            foreach ($kind in 'topLevelPackages', 'transitivePackages') {
                if (-not $f.PSObject.Properties[$kind]) { continue }
                foreach ($pkg in $f.$kind) {
                    foreach ($v in @($pkg.PSObject.Properties['vulnerabilities'] ? $pkg.vulnerabilities : @())) {
                        if ($v) { $found += [pscustomobject]@{ Project = (Split-Path $p.path -Leaf); Id = $pkg.id; Version = $pkg.resolvedVersion; Package = "$($pkg.id) $($pkg.resolvedVersion)"; Severity = $v.severity; Advisory = $v.advisoryurl } }
                    }
                }
            }
        }
    }
    @($found | Sort-Object Package, Advisory -Unique)
}

# The findings that block a release (NFR-SEC-3; WP-9.6): High or Critical, unless an exception names its advisory and package and has not
# expired. An exception is { package, advisory, reason, expires (yyyy-MM-dd), approvedBy }. Returns the blocking findings, the excepted
# ones and the exceptions that have expired or are malformed.
function Test-VulnerabilityFindings {
    param([AllowEmptyCollection()] [object[]] $Findings = @(), [AllowEmptyCollection()] [object[]] $Exceptions = @(), [DateTime] $Today = [DateTime]::UtcNow.Date)
    $valid = @(); $problems = @()
    foreach ($x in $Exceptions) {
        $names = @($x.PSObject.Properties.Name)
        $missing = @('package', 'advisory', 'reason', 'expires', 'approvedBy') | Where-Object { $_ -notin $names -or -not $x.$_ }
        if ($missing) { $problems += "An exception for $(if ('advisory' -in $names) { $x.advisory } else { 'an unnamed advisory' }) lacks $($missing -join ', ')"; continue }
        $expires = [DateTime]::MinValue
        if (-not [DateTime]::TryParseExact([string]$x.expires, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$expires)) { $problems += "The exception for $($x.advisory) has an expiry that is not yyyy-MM-dd: $($x.expires)"; continue }
        if ($expires.Date -lt $Today.Date) { $problems += "The exception for $($x.advisory) in $($x.package) expired on $($x.expires)"; continue }
        $valid += $x
    }
    $blocking = @(); $excepted = @()
    foreach ($f in $Findings | Where-Object { $_.Severity -in 'High', 'Critical' }) {
        $match = $valid | Where-Object { $_.advisory -eq $f.Advisory -and ($_.package -eq $f.Id -or $_.package -eq $f.Package) } | Select-Object -First 1
        if ($match) { $excepted += $f } else { $blocking += $f }
    }
    [pscustomobject]@{ Blocking = $blocking; Excepted = $excepted; Problems = $problems }
}

# The exceptions of build/release/vulnerability-exceptions.json, or none.
function Get-VulnerabilityExceptions {
    param([Parameter(Mandatory)] [string] $Path)
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    $doc = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    @(if ($doc.PSObject.Properties['exceptions']) { $doc.exceptions })
}

# The files of a throw-away consumer folder that keep the build files, the central package versions and the feeds of Prism-Agents out.
function Initialize-ConsumerFolder {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $PackagesFeed, [Parameter(Mandatory)] [string] $SuiteFeed)
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    $comment = '<!-- Written by build.ps1 package-check: a throw-away consumer, outside the build settings of Prism-Agents. -->'
    Set-Content (Join-Path $Path 'Directory.Build.props') "<Project>`n  $comment`n</Project>" -Encoding utf8
    Set-Content (Join-Path $Path 'Directory.Build.targets') "<Project>`n  $comment`n</Project>" -Encoding utf8
    Set-Content (Join-Path $Path 'Directory.Packages.props') "<Project>`n  $comment`n  <PropertyGroup>`n    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>`n  </PropertyGroup>`n</Project>" -Encoding utf8
    $agents = '<package pattern="PrismAI.Agents" /><package pattern="PrismAI.Agents.*" />'
    $suite = '<package pattern="PrismAI.Gateway" /><package pattern="PrismAI.Gateway.*" /><package pattern="PrismAI.Workflow" /><package pattern="PrismAI.Workflow.*" /><package pattern="PrismAI.RAG.*" />'
    # NuGet takes one source per folder: when the packages under test are in the suite's feed (pack-local), one source serves both.
    $same = [System.IO.Path]::GetFullPath($PackagesFeed).TrimEnd('\', '/') -eq [System.IO.Path]::GetFullPath($SuiteFeed).TrimEnd('\', '/')
    $sources = "    <add key=`"prism-agents`" value=`"$([System.Security.SecurityElement]::Escape($PackagesFeed))`" />" +
        $(if (-not $same) { "`n    <add key=`"suite`" value=`"$([System.Security.SecurityElement]::Escape($SuiteFeed))`" />" })
    $mapping = $(if ($same) { "    <packageSource key=`"prism-agents`">$agents$suite</packageSource>" } else { "    <packageSource key=`"prism-agents`">$agents</packageSource>`n    <packageSource key=`"suite`">$suite</packageSource>" })
    $config = @"
<?xml version="1.0" encoding="utf-8"?>
<!-- Written by build.ps1 package-check: the packages under test from their folder, the suite's other components from build/local-feed until
     they are published, and everything else from nuget.org. -->
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
$sources
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
$mapping
  </packageSourceMapping>
</configuration>
"@
    Set-Content (Join-Path $Path 'nuget.config') $config -Encoding utf8
}

# A consumer project that references packages at one version; with -Program, a program that loads each named assembly and prints its version.
function New-ConsumerProject {
    param(
        [Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Name, [AllowEmptyCollection()] [string[]] $PackageIds = @(), [string] $Version,
        # Packages each at its own version ({ Id, Version }), such as what a tool runs with.
        [AllowEmptyCollection()] [object[]] $References = @(),
        [string] $Framework = 'net11.0', [switch] $Program)
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    $all = @($PackageIds | ForEach-Object { [pscustomobject]@{ Id = $_; Version = $Version } }) + @($References)
    if ($all.Count -eq 0) { throw "The consumer $Name references no package." }
    $references = ($all | ForEach-Object { "    <PackageReference Include=`"$($_.Id)`" Version=`"$($_.Version)`" />" }) -join "`n"
    Set-Content (Join-Path $Path "$Name.csproj") @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>$Framework</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
$references
  </ItemGroup>
</Project>
"@ -Encoding utf8
    if ($Program) {
        Set-Content (Join-Path $Path 'Program.cs') @'
// Loads every assembly named on the command line from the packages this project references, and prints its informational version.
using System.Reflection;

var failed = 0;
foreach (var name in args)
{
    try
    {
        var assembly = Assembly.Load(name);
        Console.WriteLine($"{assembly.GetName().Name} {assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
    }
    catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
    {
        Console.Error.WriteLine($"{name}: {e.Message}");
        failed++;
    }
}

return failed;
'@ -Encoding utf8
    }
    Join-Path $Path "$Name.csproj"
}

# A CycloneDX bill of materials of one package, from the tool's output on a consumer that references only that package: the consumer is
# replaced by the package as the BOM's subject, and the package's own dependencies become the subject's.
function ConvertTo-PackageBom {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $PackageId, [Parameter(Mandatory)] [string] $Version)
    $bom = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -Depth 64
    $purl = "pkg:nuget/$PackageId@$Version"
    $self = @($bom.components | Where-Object { $_.PSObject.Properties['purl'] -and $_.purl -eq $purl }) | Select-Object -First 1
    $rootRef = $bom.metadata.component.'bom-ref'
    if ($self) {
        $selfRef = $self.'bom-ref'
        $bom.metadata.component = $self
        $bom.components = @($bom.components | Where-Object { $_.'bom-ref' -ne $selfRef })
        if ($bom.PSObject.Properties['dependencies']) {
            $bom.dependencies = @($bom.dependencies | Where-Object { $_.ref -ne $rootRef })
        }
    }
    $bom | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $Path -Encoding utf8
    [pscustomobject]@{ Subject = $purl; Components = @($bom.components).Count }
}

# The packages of a folder, checked to be one version of Prism-Agents.
function Get-ReleasePackages {
    param([Parameter(Mandatory)] [string] $Folder)
    $files = @(Get-ChildItem $Folder -Filter 'PrismAI.Agents*.nupkg' -File -ErrorAction SilentlyContinue)
    if ($files.Count -eq 0) { throw "There is no package of Prism-Agents in ${Folder}: run build.ps1 pack first." }
    $packages = @($files | ForEach-Object { $i = Get-PackageIdentity -Path $_.FullName; [pscustomobject]@{ Id = $i.Id; Version = $i.Version; Path = $_.FullName; Symbols = [System.IO.Path]::ChangeExtension($_.FullName, '.snupkg'); Tool = (Test-ToolPackage -Path $_.FullName) } })
    $versions = @($packages | ForEach-Object Version | Sort-Object -Unique)
    if ($versions.Count -ne 1) { throw "The packages in $Folder are of more than one version: $($versions -join ', ')." }
    $packages
}

# One throw-away consumer for each package, referencing that package alone, and one that references them all and loads every assembly,
# restored from the folder of packages under test into a packages folder of their own (the copies of Prism-Agents' packages are dropped
# from it first, so that a package packed again at the same version is not taken from it).
function Initialize-PackageConsumers {
    param([Parameter(Mandatory)] [object[]] $Packages, [Parameter(Mandatory)] [string] $Work, [Parameter(Mandatory)] [string] $PackagesFeed, [Parameter(Mandatory)] [string] $SuiteFeed)
    $version = $Packages[0].Version
    $consumers = Join-Path $Work 'consumers'
    Remove-Item $consumers -Recurse -Force -ErrorAction SilentlyContinue
    Initialize-ConsumerFolder -Path $Work -PackagesFeed $PackagesFeed -SuiteFeed $SuiteFeed
    $cache = Join-Path $Work 'packages'
    Get-ChildItem $cache -Directory -Filter 'prismai.agents*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
    # A tool cannot be referenced by a project: its consumer references what the tool runs with instead, and the tool is installed apart.
    $libraries = @($Packages | Where-Object { -not $_.Tool })
    $all = New-ConsumerProject -Path (Join-Path $consumers 'All') -Name 'PackageCheck.All' -PackageIds @($libraries.Id) -Version $version -Program
    $each = @($Packages | ForEach-Object {
            $project = if ($_.Tool) { New-ConsumerProject -Path (Join-Path $consumers $_.Id) -Name "PackageCheck.$($_.Id)" -References @(Get-ToolDependencies -Path $_.Path) }
            else { New-ConsumerProject -Path (Join-Path $consumers $_.Id) -Name "PackageCheck.$($_.Id)" -PackageIds @($_.Id) -Version $version }
            [pscustomobject]@{ Id = $_.Id; Project = $project; Tool = $_.Tool }
        })
    foreach ($project in @($all) + @($each.Project)) {
        $output = dotnet restore $project --configfile (Join-Path $Work 'nuget.config') --packages $cache --nologo 2>&1
        if ($LASTEXITCODE -ne 0) { throw "The consumer $(Split-Path $project -Leaf) does not restore from the packages:`n$($output -join "`n")" }
    }
    [pscustomobject]@{ All = $all; Each = $each; Cache = $cache; Version = $version }
}

# The package check (WP-9.6): the content of each package; a consumer that restores them from their folder alone, builds, and loads each
# assembly at the packed version; the licence allow-list and the third-party notices on the graph a consumer gets; and the vulnerability
# scan of that graph. Writes build/release/package-check.md and returns the problems.
function Invoke-PackageCheck {
    param(
        [Parameter(Mandatory)] [string] $Root,
        [Parameter(Mandatory)] [string] $PackagesFolder,
        [Parameter(Mandatory)] [string] $Work,
        [Parameter(Mandatory)] [string] $SuiteFeed,
        [Parameter(Mandatory)] [string[]] $ExpectedProjects,
        [Parameter(Mandatory)] [string[]] $Allowed,
        [AllowEmptyCollection()] [object[]] $Exceptions = @(),
        [string] $ReportPath = (Join-Path $Root 'build/release/package-check.md')
    )
    $problems = [System.Collections.Generic.List[string]]::new()
    $report = [System.Text.StringBuilder]::new()
    $packages = @(Get-ReleasePackages -Folder $PackagesFolder)
    $version = $packages[0].Version
    [void]$report.AppendLine("# Package check of Prism-Agents $version").AppendLine()
    [void]$report.AppendLine("Generated by ``build.ps1 package-check`` on $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm')) UTC from $([System.IO.Path]::GetRelativePath($Root, $PackagesFolder)).").AppendLine()

    # 1. The content of each package (PackageContentTests).
    $notices = Get-Content -LiteralPath (Join-Path $Root 'THIRD-PARTY-NOTICES.txt') -Raw
    $licenceFile = (Test-Path (Join-Path $Root 'LICENSE')) -or (Test-Path (Join-Path $Root '../../LICENSE'))
    $expectedIds = @($ExpectedProjects | ForEach-Object { $_.Replace('Prism.Agents', 'PrismAI.Agents') })
    foreach ($id in $expectedIds) { if ($id -notin $packages.Id) { $problems.Add("The packable project of $id produced no package") } }
    foreach ($id in @($packages.Id)) { if ($id -notin $expectedIds) { $problems.Add("$id is not a packable project of src/") } }
    [void]$report.AppendLine('## 1. Content').AppendLine().AppendLine('| Package | Entries | Symbols | Signed | Problems |').AppendLine('|---|---|---|---|---|')
    foreach ($p in $packages) {
        $assembly = $p.Id.Replace('PrismAI.Agents', 'Prism.Agents')
        $found = @(Test-PackageContent -Path $p.Path -AssemblyName $assembly -Notices $notices -RequireLicenceFile:$licenceFile)
        if (Test-Path -LiteralPath $p.Symbols) { $found += @(Test-PackageContent -Path $p.Symbols -AssemblyName $assembly) } else { $found += "$($p.Id): no symbol package" }
        $found | ForEach-Object { $problems.Add($_) }
        [void]$report.AppendLine("| $($p.Id) | $(@(Get-PackageEntries -Path $p.Path).Count) | $(Test-Path -LiteralPath $p.Symbols) | $(Test-PackageSigned -Path $p.Path) | $(if ($found) { $found -join '; ' } else { 'none' }) |")
    }

    # 2. The throw-away consumers.
    $consumers = Initialize-PackageConsumers -Packages $packages -Work $Work -PackagesFeed $PackagesFolder -SuiteFeed $SuiteFeed
    $assemblies = @($packages | Where-Object { -not $_.Tool } | ForEach-Object { $_.Id.Replace('PrismAI.Agents', 'Prism.Agents') })
    $run = @(dotnet run --project $consumers.All --no-restore -v q -- @assemblies 2>&1)
    $runExit = $LASTEXITCODE
    $loaded = @($run | Where-Object { $_ -match '^(Prism\.Agents\S*) (\S+)$' -and $Matches[2] -like "$version*" } | ForEach-Object { ($_ -split ' ')[0] })
    if ($runExit -ne 0) { $problems.Add("The consumer of every package did not build or run:`n$($run -join "`n")") }
    foreach ($a in $assemblies) { if ($a -notin $loaded) { $problems.Add("The consumer did not load $a at $version") } }
    # Each tool installed from the folder, as a user installs it, and its command run.
    $tools = @($packages | Where-Object Tool)
    $ran = @()
    foreach ($t in $tools) {
        $result = Test-ToolInstall -Package $t -Work $Work -Cache $consumers.Cache
        if ($result.Problem) { $problems.Add($result.Problem) } else { $ran += "$($t.Id) ($($result.Command))" }
    }
    [void]$report.AppendLine().AppendLine('## 2. A throw-away consumer').AppendLine()
    [void]$report.AppendLine("$($packages.Count) packages restored from their folder (and the suite's other components from build/local-feed) into a packages folder of their own, one consumer for each package and one for all; that one built and loaded $($loaded.Count) of $($assemblies.Count) assemblies at $version.").AppendLine()
    if ($tools.Count -gt 0) { [void]$report.AppendLine("$($ran.Count) of $($tools.Count) tools installed from the folder with dotnet tool install and their command run with --help: $(if ($ran) { $ran -join ', ' } else { 'none' }). A tool's consumer references what its deps.json says it runs with, for its licences, vulnerabilities and bill of materials.").AppendLine() }

    # 3. The licences and the notices on the graph a consumer gets. Listed without a restore: dotnet list would restore into the global
    # packages folder, where an earlier pack of this version may be.
    $graph = @{}
    foreach ($c in $consumers.Each) {
        $listing = dotnet list $c.Project package --include-transitive --format json --no-restore
        if ($LASTEXITCODE -ne 0) { throw "dotnet list package failed for the consumer of $($c.Id)" }
        foreach ($pkg in ConvertFrom-PackageListing -Json ($listing -join "`n") -Root $Work) {
            $key = "$($pkg.Id)/$($pkg.Version)"
            if (-not $graph.ContainsKey($key)) { $pkg.Projects.Clear(); $graph[$key] = $pkg }
            $graph[$key].Projects.Add($c.Id)
        }
    }
    $thirdParty = @($graph.Values | Where-Object { $_.Id -notlike 'PrismAI.*' } | Sort-Object Id, Version)
    foreach ($pkg in $thirdParty) { $pkg.Licence = Get-PackageLicence -Id $pkg.Id -Version $pkg.Version -PackagesRoot $consumers.Cache }
    $badLicences = @(Test-Licences -Packages $thirdParty -Allowed $Allowed)
    $badLicences | ForEach-Object { $problems.Add("Licence not on the allow-list: $_") }
    $uncovered = @(Test-NoticesCover -Notices ($notices -split "`r?`n") -Packages $thirdParty)
    $uncovered | ForEach-Object { $problems.Add($_) }
    [void]$report.AppendLine('## 3. Licences and notices').AppendLine()
    [void]$report.AppendLine("$($thirdParty.Count) third-party packages in the graph of the packages; $($badLicences.Count) outside the allow-list; $($uncovered.Count) missing from THIRD-PARTY-NOTICES.txt.").AppendLine()
    [void]$report.AppendLine('| Package | Version | Licence | Needed by |').AppendLine('|---|---|---|---|')
    foreach ($pkg in $thirdParty) { [void]$report.AppendLine("| $($pkg.Id) | $($pkg.Version) | $($pkg.Licence ?? 'UNKNOWN') | $(($pkg.Projects | Sort-Object -Unique) -join ', ') |") }

    # 4. The vulnerabilities of that graph.
    $findings = @()
    foreach ($c in $consumers.Each) {
        $listing = dotnet list $c.Project package --vulnerable --include-transitive --format json --no-restore
        if ($LASTEXITCODE -ne 0) { throw "dotnet list package --vulnerable failed for the consumer of $($c.Id)" }
        $findings += @(ConvertFrom-VulnerabilityListing -Json ($listing -join "`n"))
    }
    $findings = @($findings | Sort-Object Package, Advisory -Unique)
    $verdict = Test-VulnerabilityFindings -Findings $findings -Exceptions $Exceptions
    $verdict.Blocking | ForEach-Object { $problems.Add("$($_.Severity) vulnerability in $($_.Package): $($_.Advisory)") }
    $verdict.Problems | ForEach-Object { $problems.Add($_) }
    [void]$report.AppendLine().AppendLine('## 4. Vulnerabilities').AppendLine()
    [void]$report.AppendLine("$($findings.Count) known vulnerabilities in the graph; $(@($verdict.Blocking).Count) blocking (High or Critical without an exception); $(@($verdict.Excepted).Count) excepted.").AppendLine()
    foreach ($f in $findings) { [void]$report.AppendLine("- $($f.Severity): $($f.Package), $($f.Advisory)") }

    [void]$report.AppendLine().AppendLine('## Verdict').AppendLine()
    if ($problems.Count -eq 0) { [void]$report.AppendLine('Every check passed.') } else { [void]$report.AppendLine("$($problems.Count) problem(s):").AppendLine(); $problems | ForEach-Object { [void]$report.AppendLine("- $_") } }
    New-Item -ItemType Directory -Force -Path (Split-Path $ReportPath) | Out-Null
    Set-Content -LiteralPath $ReportPath -Value $report.ToString().TrimEnd() -Encoding utf8
    [pscustomobject]@{ Problems = $problems.ToArray(); Packages = $packages.Count; ThirdParty = $thirdParty.Count; Findings = $findings.Count; Loaded = $loaded.Count; Tools = $ran.Count }
}

# Installs a tool package from the folder of packages under test into a tool folder of the work folder, as dotnet tool install does for a user
# (with the consumers' NuGet settings and packages folder, so that no earlier pack at the same version is taken), and runs its command with
# --help. Returns the command and the problem, if any.
function Test-ToolInstall {
    param([Parameter(Mandatory)] [object] $Package, [Parameter(Mandatory)] [string] $Work, [Parameter(Mandatory)] [string] $Cache)
    [xml] $settings = Get-PackageEntryText -Path $Package.Path -Entry ((Get-PackageEntries -Path $Package.Path | Where-Object { $_ -like 'tools/*/any/DotnetToolSettings.xml' } | Select-Object -First 1))
    $command = $settings.DotNetCliTool.Commands.Command.Name
    $toolPath = Join-Path $Work "tools/$($Package.Id)"
    Remove-Item $toolPath -Recurse -Force -ErrorAction SilentlyContinue
    $saved = $env:NUGET_PACKAGES
    try {
        $env:NUGET_PACKAGES = $Cache
        $output = dotnet tool install $Package.Id --version $Package.Version --tool-path $toolPath --configfile (Join-Path $Work 'nuget.config') 2>&1
        if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Command = $command; Problem = "The tool $($Package.Id) does not install from the packages:`n$($output -join "`n")" } }
    }
    finally { $env:NUGET_PACKAGES = $saved }
    $exe = Join-Path $toolPath ($IsWindows ? "$command.exe" : $command)
    $help = @(& $exe --help 2>&1)
    if ($LASTEXITCODE -ne 0 -or $help.Count -eq 0) { return [pscustomobject]@{ Command = $command; Problem = "The tool $($Package.Id) installed, but '$command --help' failed (exit code $LASTEXITCODE):`n$($help -join "`n")" } }
    [pscustomobject]@{ Command = $command; Problem = $null }
}

# A CycloneDX bill of materials for each package (NFR-SEC-3; WP-9.6), made by the pinned tool of .config/dotnet-tools.json from a consumer
# that references that package alone, so that it lists exactly what installing the package brings.
function New-PackageBoms {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $PackagesFolder, [Parameter(Mandatory)] [string] $Work, [Parameter(Mandatory)] [string] $SuiteFeed, [Parameter(Mandatory)] [string] $Output)
    $packages = @(Get-ReleasePackages -Folder $PackagesFolder)
    $consumers = Initialize-PackageConsumers -Packages $packages -Work $Work -PackagesFeed $PackagesFolder -SuiteFeed $SuiteFeed
    Remove-Item $Output -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $Output | Out-Null
    Push-Location $Root
    $saved = $env:NUGET_PACKAGES
    try {
        dotnet tool restore | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'dotnet tool restore failed' }
        $env:NUGET_PACKAGES = $consumers.Cache
        foreach ($c in $consumers.Each) {
            $file = "$($c.Id).$($consumers.Version).cdx.json"
            $log = dotnet tool run dotnet-CycloneDX $c.Project --disable-package-restore -F Json -o $Output -fn $file -sn $c.Id -sv $consumers.Version -st Library 2>&1
            if ($LASTEXITCODE -ne 0) { throw "CycloneDX failed for $($c.Id):`n$($log -join "`n")" }
            $result = ConvertTo-PackageBom -Path (Join-Path $Output $file) -PackageId $c.Id -Version $consumers.Version
            [pscustomobject]@{ Package = $c.Id; Bom = $file; Components = $result.Components }
        }
    }
    finally { $env:NUGET_PACKAGES = $saved; Pop-Location }
}

# ---------------------------------------------------------------- notes and provenance

# The release notes (WP-9.6, provenance): build/release/release-notes-template.md filled from the release: the work packages of STATUS.md by
# status and its deviations (optionally since a date), the packages and images with their digests, the state of their signatures, and the
# release's own words (build/release/notes/<version>.md, committed on the release commit) as its highlights.
function New-ReleaseNotes {
    param(
        [Parameter(Mandatory)] [string] $StatusPath,
        [Parameter(Mandatory)] [string] $Version,
        [string] $Commit = '',
        [string] $PreviousVersion,
        [string] $Since,
        [string] $Date = ([DateTime]::UtcNow.ToString('yyyy-MM-dd')),
        [string] $Template = (Join-Path $PSScriptRoot '../release/release-notes-template.md'),
        # The release's own words, or none.
        [string] $Highlights,
        # The packages: { Id, Version, Sha256, Signed }.
        [AllowEmptyCollection()] [object[]] $Packages = @(),
        # The images: { name, repository, index, platforms, signed } as build/release/images.json records them.
        [AllowEmptyCollection()] [object[]] $Images = @()
    )
    $lines = @(Get-Content -LiteralPath $StatusPath)
    $workPackages = @(); $phase = ''
    $deviations = @(); $inDeviations = $false
    foreach ($line in $lines) {
        if ($line -match '^## 4\. Deviations') { $inDeviations = $true; continue }
        if ($line -match '^## ' -and $inDeviations) { $inDeviations = $false }
        if ($line -match '^### (Phase \d+ .*)$') { $phase = $Matches[1]; continue }
        if (-not $inDeviations -and $line -match '^\| (\d+\.\d+) \| ([^|]+) \| (XS|S|M|L|XL) \| [^|]* \| (.*) \|\s*$') {
            $id = $Matches[1]; $title = $Matches[2].Trim(); $status = $Matches[4].Trim()
            $state = if ($status -match '^(Done|In review|In progress|Not started)') { $Matches[1] } else { 'Unknown' }
            $workPackages += [pscustomobject]@{ Id = $id; Title = $title; Phase = $phase; State = $state }
        }
        if ($inDeviations -and $line -match '^\| (\d{4}-\d{2}-\d{2}) \| ([^|]+) \| ([^|]*) \| ([^|]*) \|') {
            if ($Since -and $Matches[1] -lt $Since) { continue }
            $deviations += [pscustomobject]@{ Date = $Matches[1]; WorkPackage = $Matches[2].Trim(); Planned = $Matches[3].Trim(); Done = $Matches[4].Trim() }
        }
    }
    $done = @($workPackages | Where-Object State -eq 'Done')
    $review = @($workPackages | Where-Object State -eq 'In review')
    $open = @($workPackages | Where-Object { $_.State -notin 'Done', 'In review' })

    $wp = [System.Text.StringBuilder]::new()
    [void]$wp.AppendLine("$($done.Count) done, $($review.Count) in review, $($open.Count) not done, of $($workPackages.Count).").AppendLine()
    foreach ($group in @(@{ Title = 'Done'; Items = $done }, @{ Title = 'In review (not part of a final release)'; Items = $review })) {
        if ($group.Items.Count -eq 0) { continue }
        [void]$wp.AppendLine("### $($group.Title)").AppendLine()
        foreach ($p in $group.Items) { [void]$wp.AppendLine("- WP-$($p.Id) $($p.Title)") }
        [void]$wp.AppendLine()
    }
    if ($open.Count -gt 0 -and $Version -notmatch '-') { [void]$wp.AppendLine("**Warning:** $($open.Count + $review.Count) work package(s) are not done in a stable release.") }

    # A relative link of STATUS.md points into the design folder, which the published notes are not beside: its text is kept, the link dropped.
    $unlink = { param($text) [regex]::Replace($text, '\[([^\]]+)\]\((?![a-z]+:)[^)]*\)', '$1') }
    $dv = if ($deviations.Count -eq 0) { 'None recorded.' } else { ($deviations | ForEach-Object { "- $($_.Date), WP-$($_.WorkPackage): $(& $unlink $_.Done)" }) -join "`n" }
    $pk = if ($Packages.Count -eq 0) { 'None in this record.' } else {
        (@('| Package | Version | SHA-256 | Signed |', '|---|---|---|---|') + @($Packages | Sort-Object Id | ForEach-Object { "| $($_.Id) | $($_.Version) | ``$($_.Sha256)`` | $(if ($_.Signed) { 'yes' } else { 'no' }) |" })) -join "`n"
    }
    $im = if ($Images.Count -eq 0) { 'None in this record.' } else {
        (@('| Image | Index digest | Platforms | Signed |', '|---|---|---|---|') + @($Images | ForEach-Object {
                    $platforms = ($_.platforms.PSObject.Properties | ForEach-Object { "$($_.Name) ``$($_.Value)``" }) -join '<br>'
                    "| $($_.repository) | ``$($_.index)`` | $platforms | $(if ($_.PSObject.Properties['signed'] -and $_.signed) { 'yes' } else { 'no' }) |"
                })) -join "`n"
    }
    $unsigned = @($Packages | Where-Object { -not $_.Signed }).Count + @($Images | Where-Object { -not ($_.PSObject.Properties['signed'] -and $_.signed) }).Count
    $signing = if ($unsigned -gt 0) { "**Not signed.** Signing is deferred by the owner's decision of 2026-12-23: $unsigned artefact(s) of this record carry no signature, and the publish job refuses to publish an unsigned one (``build.ps1 signatures -RequireSignatures``)." } else { 'Every package and image is signed; the publish job verified the signatures before publishing.' }
    $from = if ($PreviousVersion) { "since $PreviousVersion" } else { 'the first release' }
    $values = [ordered]@{
        Version = $Version; Date = $Date; Commit = ($Commit ? $Commit : 'unknown'); From = $from
        Highlights = ($Highlights ? $Highlights.Trim() : 'None written for this release (build/release/notes/<version>.md).')
        Packages = $pk; Images = $im; Signing = $signing; WorkPackages = $wp.ToString().TrimEnd(); Deviations = $dv
    }
    $text = ([System.IO.File]::ReadAllText($Template) -replace "`r`n", "`n")
    # The template's own comment, which tells the maker how it is filled, is not part of the notes.
    $text = [regex]::Replace($text, '(?s)<!--.*?-->\n*', '')
    foreach ($key in $values.Keys) { $text = $text.Replace("{{$key}}", [string]$values[$key]) }
    $left = [regex]::Matches($text, '\{\{(\w+)\}\}') | ForEach-Object { $_.Groups[1].Value }
    if ($left) { throw "The release notes template names values that are not known: $(($left | Sort-Object -Unique) -join ', ')." }
    $text.TrimEnd() + "`n"
}

# A record of how each artefact was built, in the shape of an in-toto statement with a SLSA provenance predicate. Unsigned: in the pipeline,
# actions/attest-build-provenance signs an attestation of the same artefacts; this file is the local and readable form of it.
function New-ProvenanceStatement {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Artifacts,
        [Parameter(Mandatory)] [string] $Version,
        [string] $Commit = '',
        [string] $Repository = '',
        [string] $Builder = 'local: products/Prism-Agents/build.ps1 release',
        [string] $Sdk = '',
        [string] $Started = '',
        [string] $Finished = ''
    )
    $subjects = @($Artifacts | Sort-Object { Split-Path $_ -Leaf } | ForEach-Object { [ordered]@{ name = (Split-Path $_ -Leaf); digest = [ordered]@{ sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } } })
    [ordered]@{
        _type = 'https://in-toto.io/Statement/v1'
        subject = $subjects
        predicateType = 'https://slsa.dev/provenance/v1'
        predicate = [ordered]@{
            buildDefinition = [ordered]@{
                buildType = 'https://github.com/oss-brewers/Prism-AI/products/Prism-Agents/build.ps1@v1'
                externalParameters = [ordered]@{ tag = "$($script:TagPrefix)$Version"; version = $Version; command = "./build.ps1 release -Version $Version" }
                internalParameters = [ordered]@{ sdk = $Sdk; os = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription; continuousIntegrationBuild = $true }
                resolvedDependencies = @([ordered]@{ uri = "git+$Repository"; digest = [ordered]@{ gitCommit = $Commit } })
            }
            runDetails = [ordered]@{
                builder = [ordered]@{ id = $Builder }
                metadata = [ordered]@{ startedOn = $Started; finishedOn = $Finished }
            }
        }
    }
}

Export-ModuleMember -Function Test-SemVer, Get-ReleaseVersionFromTag, Compare-SemVer, Get-PreviousRelease, Get-ApiEntries, Get-RemovedApi, Test-ReleaseVersion,
    Get-ShippedApi, Get-ReleaseVersionProblems, Select-ReleaseProjects, Set-ZipTimestamp, Get-PackageEntries, Get-PackageEntryText, Get-PackageIdentity, Test-PackageContent, Test-NoticesCover,
    Test-PackageSigned, Test-PackageSignatures, Test-ToolPackage, Get-ToolDependencies, Test-ToolInstall, Compare-PackageFolders, ConvertFrom-PackageListing, ConvertFrom-VulnerabilityListing, Test-VulnerabilityFindings,
    Get-VulnerabilityExceptions, Initialize-ConsumerFolder, New-ConsumerProject, ConvertTo-PackageBom, Get-ReleasePackages, Initialize-PackageConsumers, Invoke-PackageCheck,
    New-PackageBoms, New-ReleaseNotes, New-ProvenanceStatement
