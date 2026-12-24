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
    if ($name -like '*.snupkg') {
        $expected = @("lib/$Framework/$AssemblyName.pdb")
    }
    else {
        $expected = @("lib/$Framework/$AssemblyName.dll", "lib/$Framework/$AssemblyName.xml", 'README.md', 'NOTICE', 'THIRD-PARTY-NOTICES.txt') + @(if ($RequireLicenceFile) { 'LICENSE' })
    }
    $allowed = $expected + @(if ($name -notlike '*.snupkg') { 'LICENSE' })
    foreach ($e in $expected) { if ($e -notin $entries) { $problems += "${name}: lacks $e" } }
    foreach ($e in $entries) { if (-not (& $isNuGetPart $e) -and $e -notin $allowed) { $problems += "${name}: holds $e, which a package of Prism-Agents should not" } }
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
    $suite = '<package pattern="PrismAI.Gateway" /><package pattern="PrismAI.Gateway.*" /><package pattern="PrismAI.Workflow" /><package pattern="PrismAI.Workflow.*" />'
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
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [string[]] $PackageIds, [Parameter(Mandatory)] [string] $Version, [string] $Framework = 'net11.0', [switch] $Program)
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    $references = ($PackageIds | ForEach-Object { "    <PackageReference Include=`"$_`" Version=`"$Version`" />" }) -join "`n"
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
    $packages = @($files | ForEach-Object { $i = Get-PackageIdentity -Path $_.FullName; [pscustomobject]@{ Id = $i.Id; Version = $i.Version; Path = $_.FullName; Symbols = [System.IO.Path]::ChangeExtension($_.FullName, '.snupkg') } })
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
    $all = New-ConsumerProject -Path (Join-Path $consumers 'All') -Name 'PackageCheck.All' -PackageIds @($Packages.Id) -Version $version -Program
    $each = @($Packages | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Project = (New-ConsumerProject -Path (Join-Path $consumers $_.Id) -Name "PackageCheck.$($_.Id)" -PackageIds @($_.Id) -Version $version) } })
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
    $licenceFile = (Test-Path (Join-Path $Root 'LICENSE')) -or (Test-Path (Join-Path $Root '../LICENSE'))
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
    $assemblies = @($packages | ForEach-Object { $_.Id.Replace('PrismAI.Agents', 'Prism.Agents') })
    $run = @(dotnet run --project $consumers.All --no-restore -v q -- @assemblies 2>&1)
    $loaded = @($run | Where-Object { $_ -match '^(Prism\.Agents\S*) (\S+)$' -and $Matches[2] -like "$version*" } | ForEach-Object { ($_ -split ' ')[0] })
    if ($LASTEXITCODE -ne 0) { $problems.Add("The consumer of every package did not build or run:`n$($run -join "`n")") }
    foreach ($a in $assemblies) { if ($a -notin $loaded) { $problems.Add("The consumer did not load $a at $version") } }
    [void]$report.AppendLine().AppendLine('## 2. A throw-away consumer').AppendLine()
    [void]$report.AppendLine("$($packages.Count) packages restored from their folder (and the suite's other components from build/local-feed) into a packages folder of their own, one consumer for each package and one for all; that one built and loaded $($loaded.Count) of $($assemblies.Count) assemblies at $version.").AppendLine()

    # 3. The licences and the notices on the graph a consumer gets.
    $graph = @{}
    foreach ($c in $consumers.Each) {
        $listing = dotnet list $c.Project package --include-transitive --format json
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
        $listing = dotnet list $c.Project package --vulnerable --include-transitive --format json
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
    [pscustomobject]@{ Problems = $problems.ToArray(); Packages = $packages.Count; ThirdParty = $thirdParty.Count; Findings = $findings.Count; Loaded = $loaded.Count }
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

# The release notes (WP-9.6, provenance): generated from the work packages of STATUS.md, by status, and its deviations, optionally since a date.
function New-ReleaseNotes {
    param(
        [Parameter(Mandatory)] [string] $StatusPath,
        [Parameter(Mandatory)] [string] $Version,
        [string] $Commit = '',
        [string] $PreviousVersion,
        [string] $Since,
        [string] $Date = ([DateTime]::UtcNow.ToString('yyyy-MM-dd'))
    )
    $lines = @(Get-Content -LiteralPath $StatusPath)
    $packages = @(); $phase = ''
    $deviations = @(); $inDeviations = $false
    foreach ($line in $lines) {
        if ($line -match '^## 4\. Deviations') { $inDeviations = $true; continue }
        if ($line -match '^## ' -and $inDeviations) { $inDeviations = $false }
        if ($line -match '^### (Phase \d+ .*)$') { $phase = $Matches[1]; continue }
        if (-not $inDeviations -and $line -match '^\| (\d+\.\d+) \| ([^|]+) \| (XS|S|M|L|XL) \| [^|]* \| (.*) \|\s*$') {
            $id = $Matches[1]; $title = $Matches[2].Trim(); $status = $Matches[4].Trim()
            $state = if ($status -match '^(Done|In review|In progress|Not started)') { $Matches[1] } else { 'Unknown' }
            $packages += [pscustomobject]@{ Id = $id; Title = $title; Phase = $phase; State = $state }
        }
        if ($inDeviations -and $line -match '^\| (\d{4}-\d{2}-\d{2}) \| ([^|]+) \| ([^|]*) \| ([^|]*) \|') {
            if ($Since -and $Matches[1] -lt $Since) { continue }
            $deviations += [pscustomobject]@{ Date = $Matches[1]; WorkPackage = $Matches[2].Trim(); Planned = $Matches[3].Trim(); Done = $Matches[4].Trim() }
        }
    }
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# Prism-Agents $Version").AppendLine()
    $from = if ($PreviousVersion) { "since $PreviousVersion" } else { 'the first release' }
    [void]$sb.AppendLine("Release notes generated by ``build.ps1 release-notes`` on $Date$(if ($Commit) { " from commit $Commit" }), $from, from design/Prism-Agents/implementation/STATUS.md.").AppendLine()
    $done = @($packages | Where-Object State -eq 'Done')
    $review = @($packages | Where-Object State -eq 'In review')
    $open = @($packages | Where-Object { $_.State -notin 'Done', 'In review' })
    [void]$sb.AppendLine('## Work packages').AppendLine()
    [void]$sb.AppendLine("$($done.Count) done, $($review.Count) in review, $($open.Count) not done, of $($packages.Count).").AppendLine()
    foreach ($group in @(@{ Title = 'Done'; Items = $done }, @{ Title = 'In review (not part of a final release)'; Items = $review })) {
        if ($group.Items.Count -eq 0) { continue }
        [void]$sb.AppendLine("### $($group.Title)").AppendLine()
        foreach ($p in $group.Items) { [void]$sb.AppendLine("- WP-$($p.Id) $($p.Title)") }
        [void]$sb.AppendLine()
    }
    [void]$sb.AppendLine('## Deviations from the plan and the design').AppendLine()
    if ($deviations.Count -eq 0) { [void]$sb.AppendLine('None recorded.').AppendLine() }
    foreach ($d in $deviations) { [void]$sb.AppendLine("- $($d.Date), WP-$($d.WorkPackage): $($d.Done)") }
    if ($deviations.Count -gt 0) { [void]$sb.AppendLine() }
    if ($open.Count -gt 0 -and $Version -notmatch '-') { [void]$sb.AppendLine("**Warning:** $($open.Count + $review.Count) work package(s) are not done in a stable release.").AppendLine() }
    $sb.ToString().TrimEnd() + "`n"
}

# A record of how each artefact was built, in the shape of an in-toto statement with a SLSA provenance predicate. Unsigned: in the pipeline,
# actions/attest-build-provenance signs an attestation of the same artefacts; this file is the local and readable form of it.
function New-ProvenanceStatement {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]] $Artifacts,
        [Parameter(Mandatory)] [string] $Version,
        [string] $Commit = '',
        [string] $Repository = '',
        [string] $Builder = 'local: Prism-Agents/build.ps1 release',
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
                buildType = 'https://github.com/oss-brewers/Prism-AI/Prism-Agents/build.ps1@v1'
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
    Get-ShippedApi, Get-ReleaseVersionProblems, Set-ZipTimestamp, Get-PackageEntries, Get-PackageEntryText, Get-PackageIdentity, Test-PackageContent, Test-NoticesCover,
    Test-PackageSigned, Test-PackageSignatures, Compare-PackageFolders, ConvertFrom-PackageListing, ConvertFrom-VulnerabilityListing, Test-VulnerabilityFindings,
    Get-VulnerabilityExceptions, Initialize-ConsumerFolder, New-ConsumerProject, ConvertTo-PackageBom, Get-ReleasePackages, Initialize-PackageConsumers, Invoke-PackageCheck,
    New-PackageBoms, New-ReleaseNotes, New-ProvenanceStatement
