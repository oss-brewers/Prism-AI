# The release notes (WP-9.12): written from the changes since the previous release tag (v*) to artifacts/release/notes.md,
# for the release pipeline to publish with the release. The commits are grouped by the work package their subject names;
# the notes open with what an operator needs to upgrade, read from the code: the relational schema version the release
# needs, the canvas schema versions it imports, the range of checkpoint envelopes it resumes, and the API operations it
# deprecates, with their sunset (the compatibility policy, docs/deploy/upgrade.md).
#
#   ./build.ps1 release-notes                 the notes of HEAD; PRISM_RAG_VERSION names the version (else VersionPrefix)
#   PRISM_RAG_PREVIOUS_TAG=v1.0.0 ./build.ps1 release-notes
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$repository = Split-Path -Parent $Context.SolutionRoot
$root = $Context.SolutionRoot
$version = if ($env:PRISM_RAG_VERSION) { $env:PRISM_RAG_VERSION } else {
    [regex]::Match((Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props')), '<VersionPrefix>([^<]+)</VersionPrefix>').Groups[1].Value
}

function Read-Match([string]$File, [string]$Pattern, [string]$What) {
    $match = [regex]::Match([IO.File]::ReadAllText((Join-Path $root $File)), $Pattern)
    if (-not $match.Success) { throw "$What was not found in $File." }
    return $match
}

# What the release needs and reads, from the code.
$schema = Read-Match 'src/BuildingBlocks/PrismRag.Infrastructure/Persistence/SchemaVersion.cs' 'Current \{ get; \} = new\((\d+), (\d+)\)' 'The relational schema version'
$canvas = Read-Match 'src/BuildingBlocks/PrismRag.AI/Canvas/CanvasModel.cs' 'CurrentSchemaVersion = "([^"]+)"' 'The canvas schema version'
$oldest = Read-Match 'src/BuildingBlocks/PrismRag.AI/Runs/PostgresCheckpointStore.cs' 'OldestVersion = (\d+);' 'The oldest checkpoint envelope version'
$newest = Read-Match 'src/BuildingBlocks/PrismRag.AI/Runs/PostgresCheckpointStore.cs' 'public const int CurrentVersion = (\d+);' 'The current checkpoint envelope version'
$description = Get-Content -Raw -LiteralPath (Join-Path $root 'openapi/v1.json') | ConvertFrom-Json -AsHashtable
$deprecated = foreach ($path in $description.paths.Keys | Sort-Object) {
    foreach ($method in $description.paths[$path].Keys | Sort-Object) {
        $operation = $description.paths[$path][$method]
        if ($operation -is [System.Collections.IDictionary] -and $operation['deprecated']) {
            $successor = if ($operation['x-successor']) { "; use ``$($operation['x-successor'])``" } else { '' }
            "- ``$($method.ToUpperInvariant()) $path``: deprecated on $(([datetime]$operation['x-deprecated-since']).ToString('yyyy-MM-dd')), removed no earlier than $(([datetime]$operation['x-sunset']).ToString('yyyy-MM-dd'))$successor"
        }
    }
}

# The changes since the previous release tag, grouped by work package.
$previous = if ($env:PRISM_RAG_PREVIOUS_TAG) { $env:PRISM_RAG_PREVIOUS_TAG } else {
    $tags = @(& git -C $repository tag --list 'v*' --sort=-version:refname --merged HEAD 2>$null | Where-Object { $_ -ne "v$version" })
    if ($tags.Count -gt 0) { $tags[0] } else { $null }
}
$range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }
$subjects = @(& git -C $repository log --no-merges --format='%s' $range)
if ($LASTEXITCODE -ne 0) { throw "git log $range failed." }
$groups = [ordered]@{}
$other = [System.Collections.Generic.List[string]]::new()
foreach ($subject in $subjects) {
    $match = [regex]::Match($subject, '^(WP-\d+\.\d+)[:,]?\s+(.+)$')
    if ($match.Success) {
        if (-not $groups.Contains($match.Groups[1].Value)) { $groups[$match.Groups[1].Value] = [System.Collections.Generic.List[string]]::new() }
        $groups[$match.Groups[1].Value].Add($match.Groups[2].Value)
    }
    else {
        $other.Add($subject)
    }
}

$notes = [System.Text.StringBuilder]::new()
[void]$notes.AppendLine("# Prism-RAG $version").AppendLine()
[void]$notes.AppendLine($(if ($previous) { "The changes since $previous." } else { 'The first release.' })).AppendLine()
[void]$notes.AppendLine('## Upgrading').AppendLine()
[void]$notes.AppendLine("- Run the migrator of this release before the hosts (docs/deploy/upgrade.md). The hosts need the relational schema **$($schema.Groups[1].Value).$($schema.Groups[2].Value)** or a later minor version of it.")
[void]$notes.AppendLine("- Canvas documents of schema **$($canvas.Groups[1].Value)** and every earlier supported version import.")
[void]$notes.AppendLine("- Runs suspended by a release that wrote checkpoint envelopes **$($oldest.Groups[1].Value) to $($newest.Groups[1].Value)** resume after the upgrade.")

# What the previous release wrote, from its own source at its tag: a major schema step rules out a rolling upgrade, and an
# envelope it wrote that this release no longer reads needs the suspended runs drained first (design 07, section 10.4).
if ($previous) {
    $before = (& git -C $repository show "${previous}:Prism-RAG/src/BuildingBlocks/PrismRag.Infrastructure/Persistence/SchemaVersion.cs" 2>$null) -join "`n"
    $major = [regex]::Match($before, 'Current \{ get; \} = new\((\d+), (\d+)\)')
    if ($major.Success -and [int]$major.Groups[1].Value -lt [int]$schema.Groups[1].Value) {
        [void]$notes.AppendLine("- **No rolling upgrade:** the schema's major version rises from $($major.Groups[1].Value) to $($schema.Groups[1].Value). Stop every host of $previous, run the migrator, then start the hosts of this release.")
    }

    $written = [regex]::Match(((& git -C $repository show "${previous}:Prism-RAG/src/BuildingBlocks/PrismRag.AI/Runs/PostgresCheckpointStore.cs" 2>$null) -join "`n"), 'public const int CurrentVersion = (\d+);')
    if ($written.Success -and [int]$written.Groups[1].Value -lt [int]$oldest.Groups[1].Value) {
        [void]$notes.AppendLine("- **Drain first:** $previous wrote checkpoint envelopes of version $($written.Groups[1].Value), which this release no longer reads. Before the upgrade, let the suspended runs end or cancel them.")
    }
}
if ($deprecated) {
    [void]$notes.AppendLine('- Deprecated API operations, which answer with the `Deprecation` and `Sunset` headers:')
    foreach ($line in $deprecated) { [void]$notes.AppendLine("  $line") }
}
else {
    [void]$notes.AppendLine('- No API operation is deprecated.')
}

[void]$notes.AppendLine().AppendLine('## Changes').AppendLine()
foreach ($package in $groups.Keys | Sort-Object { [version]($_ -replace '^WP-', '') }) {
    [void]$notes.AppendLine("### $package").AppendLine()
    foreach ($line in $groups[$package] | Select-Object -Unique) { [void]$notes.AppendLine("- $line") }
    [void]$notes.AppendLine()
}

if ($other.Count -gt 0) {
    [void]$notes.AppendLine('### Other changes').AppendLine()
    foreach ($line in $other | Select-Object -Unique) { [void]$notes.AppendLine("- $line") }
    [void]$notes.AppendLine()
}

$output = Join-Path $Context.ArtifactsRoot 'release/notes.md'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $output) | Out-Null
[IO.File]::WriteAllText($output, $notes.ToString().Replace("`r`n", "`n").TrimEnd() + "`n", [Text.UTF8Encoding]::new($false))
Write-Host "Wrote the notes of $version ($($subjects.Count) commits in $($groups.Count) work packages) to $output."
