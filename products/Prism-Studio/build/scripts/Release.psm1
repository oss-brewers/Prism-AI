# The release check of Prism AI Studio (T12.7; design/Prism-Studio/implementation/13-phase-t12-release.md): every gate of document 00, section 5,
# every tier, the requirement suites' records, the matrix with no uncovered requirement, STATUS with every package done and every deviation closed
# or accepted by the owner, no pre-release package outside build/prerelease.allow.txt, the versions, the public-API baselines and the frozen API
# description; and the software bill of materials and the signing step of the release's artefacts.
# build.ps1 imports this module; tests/build/ReleaseCheck.Tests.ps1 tests it (Pester 3).
#
# Every target build.ps1 runs writes its outcome to the ledger, TestResults/ledger/<target>.json, with the commit and whether the tree was clean.
# The release check takes a step as passed when the ledger shows it passed at the commit being released, from a clean tree; otherwise it runs it
# (or, with -Quick, reports it). So the hour-long suites are not run again when their run at this commit is recorded, and their evidence is read
# from the records folder (TestResults/records, or -Records).

Set-StrictMode -Version Latest

# The steps of the release, in the order they run: the gates of document 00, section 5, and every tier. Long marks the suites that take an hour
# or need the images (./build.ps1 images first).
$script:ReleaseSteps = @(
    @{ Target = 'verify'; Gate = 'Build: format, warnings as errors, the dependency checks' },
    @{ Target = 'build-tests'; Gate = "The build's own tests" },
    @{ Target = 'status'; Gate = 'The plan and its matrix' },
    @{ Target = 'docs'; Gate = 'The documents against the product' },
    @{ Target = 'test-unit'; Gate = 'Tier Unit; Time: within 5 minutes' },
    @{ Target = 'test-component'; Gate = 'Tier Component' },
    @{ Target = 'test-runtime'; Gate = 'Tier Runtime' },
    @{ Target = 'test-contract'; Gate = 'Contract: each plane binding passes its suite' },
    @{ Target = 'test-without-context'; Gate = 'Without context: every tier it names' },
    @{ Target = 'test-e2e'; Gate = 'Tier E2E' },
    @{ Target = 'test-security'; Gate = 'Tier Security' },
    @{ Target = 'arch'; Gate = 'Architecture: the reference rules and StudioRunsNothingTests' },
    @{ Target = 'openapi-check'; Gate = 'API: the committed description, and no breaking difference from version 1' },
    @{ Target = 'web-lint'; Gate = "The client's lint and types" },
    @{ Target = 'test-web'; Gate = 'Client: no path outside the description; tier Web' },
    @{ Target = 'web-build'; Gate = "The client's build and budgets" },
    @{ Target = 'test-browser'; Gate = 'Tier Browser' },
    @{ Target = 'coverage'; Gate = 'Coverage: the merge of the tiers above' },
    @{ Target = 'coverage-gate'; Gate = 'Coverage: the thresholds' },
    @{ Target = 'mutation'; Gate = 'Mutation: 70 % for Canvas and Runtime' },
    @{ Target = 'scan'; Gate = 'Vulnerabilities, licences, secrets' },
    @{ Target = 'pack'; Gate = 'The packages, against build/packages.txt' },
    @{ Target = 'images'; Gate = 'The images'; Long = $true },
    @{ Target = 'test-load'; Gate = 'Tier Load: the performance requirements'; Long = $true },
    @{ Target = 'test-deployment'; Gate = 'Tier Deployment: the profiles and ChaosSuite'; Long = $true }
)

# The performance requirements whose budgets the requirements set for the reference environment (section 9): their evidence must say it ran there.
$script:ReferenceEnvironmentRequirements = @('STU-PERF-2', 'STU-PERF-3', 'STU-PERF-4', 'STU-PERF-5')
# ChaosSuite runs for an hour for the release (T12.5: PRISM_STUDIO_CHAOS_MINUTES=60).
$script:ChaosMinutes = 60
# The unit tier's time (document 00, section 5, Time).
$script:UnitTierSeconds = 300

function New-Gap([string] $Kind, [string] $Item, [string] $Detail) { [pscustomobject]@{ Kind = $Kind; Item = $Item; Detail = $Detail } }

function Get-ReleaseSteps { $script:ReleaseSteps | ForEach-Object { [pscustomobject]$_ } }

# The commit of the working tree, and whether it is clean (no change to a tracked file and no untracked file that is not ignored).
function Get-TreeState([Parameter(Mandatory)] [string] $Root) {
    $commit = (git -C $Root rev-parse HEAD 2>$null) ?? ''
    $changes = @(git -C $Root status --porcelain 2>$null)
    [pscustomobject]@{ Commit = $commit; Clean = ($changes.Count -eq 0) }
}

# Records a target's outcome in the ledger. Called by build.ps1 when a target ends.
function Write-LedgerEntry {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Target, [Parameter(Mandatory)] [bool] $Passed, [double] $Seconds = 0)
    $state = Get-TreeState -Root $Root
    $folder = Join-Path $Root 'TestResults/ledger'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    [ordered]@{
        target  = $Target
        passed  = $Passed
        commit  = $state.Commit
        clean   = $state.Clean
        at      = [DateTimeOffset]::UtcNow.ToString('o')
        seconds = [math]::Round($Seconds, 1)
        machine = "$([System.Environment]::OSVersion); $([System.Environment]::ProcessorCount) processors"
    } | ConvertTo-Json | Set-Content (Join-Path $folder "$Target.json") -Encoding utf8
}

function Read-LedgerEntry([string] $Ledger, [string] $Target) {
    $file = Join-Path $Ledger "$Target.json"
    if (-not (Test-Path -LiteralPath $file)) { return $null }
    Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
}

# The steps: each passed at this commit from a clean tree by the ledger, else run by $Runner (unless -Quick), else a gap. A target that has not
# arrived is a gap of its own.
function Test-ReleaseSteps {
    param(
        [Parameter(Mandatory)] [string] $Ledger,
        [Parameter(Mandatory)] [AllowEmptyString()] [string] $Commit,
        [Parameter(Mandatory)] [object[]] $Steps,
        [AllowEmptyCollection()] [string[]] $NotReady = @(),
        [switch] $Quick,
        [scriptblock] $Runner
    )
    foreach ($step in $Steps) {
        $entry = Read-LedgerEntry $Ledger $step.Target
        $passedHere = $entry -and $entry.passed -and $entry.commit -eq $Commit -and $entry.clean
        if (-not $passedHere) {
            if ($step.Target -in $NotReady) { New-Gap 'Step' $step.Target "the target has not arrived ($($step.Gate))"; continue }
            if ($Quick -or -not $Runner) {
                $why = if (-not $entry) { 'no run recorded' } elseif (-not $entry.passed) { "failed at $($entry.commit)" } elseif ($entry.commit -ne $Commit) { "last passed at $($entry.commit), not at $Commit" } else { 'passed on a tree with uncommitted changes' }
                New-Gap 'Step' $step.Target "$why ($($step.Gate)): run ./build.ps1 $($step.Target)"
                continue
            }
            if (-not (& $Runner $step.Target)) { New-Gap 'Step' $step.Target "failed ($($step.Gate))"; continue }
            $entry = Read-LedgerEntry $Ledger $step.Target
        }
        if ($step.Target -eq 'test-unit' -and $entry -and $entry.seconds -gt $script:UnitTierSeconds) {
            New-Gap 'Step' 'test-unit' "took $($entry.seconds) s, over the $($script:UnitTierSeconds) s of the gate Time"
        }
    }
}

# The suites that write evidence (RequirementEvidence.Write("STU-…", nameof(Suite), …) in the tests): requirement and suite.
function Get-EvidenceWriters([Parameter(Mandatory)] [string] $Root) {
    Get-ChildItem (Join-Path $Root 'tests') -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } | ForEach-Object {
        foreach ($m in [regex]::Matches((Get-Content -LiteralPath $_.FullName -Raw), 'RequirementEvidence\.Write\("(STU-[A-Z]+-\d+)",\s*nameof\((\w+)\)')) {
            [pscustomobject]@{ Requirement = $m.Groups[1].Value; Suite = $m.Groups[2].Value }
        }
    } | Sort-Object Requirement, Suite -Unique
}

# The evidence of the run: a file for each requirement a suite writes, from the reference environment where the requirement's budget is set
# for it, and ChaosSuite for an hour.
function Test-SuiteEvidence {
    param([Parameter(Mandatory)] [string] $Records, [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Writers)
    foreach ($writer in $Writers) {
        $file = Join-Path $Records "$($writer.Requirement).$($writer.Suite).json"
        if (-not (Test-Path -LiteralPath $file)) { New-Gap 'Evidence' $writer.Requirement "no evidence of $($writer.Suite) in $Records"; continue }
        $record = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        if ($writer.Requirement -in $script:ReferenceEnvironmentRequirements -and -not $record.referenceEnvironment) {
            New-Gap 'Evidence' $writer.Requirement "$($writer.Suite) ran on $($record.machine), not on the reference environment (PRISM_STUDIO_REFERENCE_ENV=1)"
        }
        if ($writer.Suite -eq 'ChaosSuite' -and $record.evidence.PSObject.Properties['minutes'] -and [double]$record.evidence.minutes -lt $script:ChaosMinutes) {
            New-Gap 'Evidence' $writer.Requirement "ChaosSuite ran $([math]::Round([double]$record.evidence.minutes, 1)) minutes; the release needs $($script:ChaosMinutes) (PRISM_STUDIO_CHAOS_MINUTES=$($script:ChaosMinutes))"
        }
    }
}

# The table rows of a Markdown section, as arrays of trimmed cells (the header and the rule left out).
function Get-TableRows([string] $Text) {
    foreach ($line in ($Text -split "`n")) {
        $line = $line.Trim()
        if (-not $line.StartsWith('|') -or $line -match '^\|[\s|:-]+\|$') { continue }
        , @($line.Trim('|') -split '(?<!\\)\|' | ForEach-Object { $_.Trim() })
    }
}

function Get-Section([string] $Text, [string] $Heading) {
    $start = $Text.IndexOf($Heading, [StringComparison]::Ordinal)
    if ($start -lt 0) { return '' }
    $rest = $Text.Substring($start + $Heading.Length)
    $next = [regex]::Match($rest, '(?m)^## ')
    if ($next.Success) { $rest.Substring(0, $next.Index) } else { $rest }
}

# The committed records: every quality requirement's row in records/t12.5-requirement-suites.md is Met; release-1.0.md has each release criterion
# of the requirements, section 12, with its evidence, Met.
function Test-ReleaseRecords([Parameter(Mandatory)] [string] $Design) {
    $folder = Join-Path $Design 'implementation/records'
    $suites = Join-Path $folder 't12.5-requirement-suites.md'
    if (-not (Test-Path -LiteralPath $suites)) { New-Gap 'Record' 't12.5-requirement-suites.md' 'missing' }
    else {
        foreach ($row in Get-TableRows (Get-Section (Get-Content -LiteralPath $suites -Raw) '## The requirements')) {
            if ($row[0] -notmatch '^STU-' -or $row.Count -lt 5) { continue }
            if ($row[4] -notmatch '^Met$') { New-Gap 'Record' $row[0] "$($row[4]) (records/t12.5-requirement-suites.md)" }
        }
    }
    $requirements = Get-Content -LiteralPath (Join-Path $Design 'product/requirements/system-requirements.md') -Raw
    $criteria = @([regex]::Matches((Get-Section $requirements '## 12. Release criteria'), '(?m)^(\d+)\. ') | ForEach-Object { $_.Groups[1].Value })
    $release = Join-Path $folder 'release-1.0.md'
    if (-not (Test-Path -LiteralPath $release)) { New-Gap 'Record' 'release-1.0.md' 'missing'; return }
    $rows = @{}
    foreach ($row in Get-TableRows (Get-Section (Get-Content -LiteralPath $release -Raw) '## The release criteria')) { if ($row[0] -match '^\d+$') { $rows[$row[0]] = $row } }
    foreach ($criterion in $criteria) {
        if (-not $rows.ContainsKey($criterion)) { New-Gap 'Record' "criterion $criterion" 'no row in records/release-1.0.md'; continue }
        $row = $rows[$criterion]
        if ($row.Count -lt 5 -or -not $row[2]) { New-Gap 'Record' "criterion $criterion" 'no evidence named in records/release-1.0.md'; continue }
        if ($row[3] -ne 'Met') { New-Gap 'Record' "criterion $criterion" "$($row[3]): waits for $($row[4]) (records/release-1.0.md)" }
    }
}

# Words in a deviation's last column, or an open item's state, that say it is not closed. "Accepted by the owner" closes either.
$script:OpenDeviation = 'to be brought in line|when the design is next revised|when next revised|when the owner agrees|re-run when|\(open item\)|^Open item|^-$|^$|to name the'
$script:ClosedItem = '^(Done|Closed|Resolved|Not needed)'

# STATUS: every work package done, every milestone reached, every deviation closed, every open item closed, or accepted by the owner.
function Test-StatusForRelease([Parameter(Mandatory)] [string] $Path) {
    $text = (Get-Content -LiteralPath $Path -Raw) -replace "`r`n", "`n"
    foreach ($m in [regex]::Matches($text, '(?m)^\| (T\d+\.\d+) \| [^|]+ \| [SML] \| [^|]* \| ([^|]+) \|')) {
        if ($m.Groups[2].Value.Trim() -ne 'Done') { New-Gap 'Status' $m.Groups[1].Value "$($m.Groups[2].Value.Trim()) (STATUS, section 3)" }
    }
    foreach ($row in Get-TableRows (Get-Section $text '## 1. Summary')) {
        if ($row.Count -eq 3 -and $row[0] -notin 'Milestone' -and $row[1] -match '^T\d+') {
            if ($row[2] -notmatch '^Reached') { New-Gap 'Status' "milestone $($row[0])" "$($row[2]) (STATUS, section 1)" }
        }
    }
    foreach ($row in Get-TableRows (Get-Section $text '## 5. Deviations')) {
        if ($row.Count -lt 4 -or $row[0] -eq 'Date') { continue }
        $last = $row[$row.Count - 1]
        if ($last -match 'Accepted by the owner') { continue }
        if ($last -match $script:OpenDeviation) {
            $what = $row[2]; if ($what.Length -gt 90) { $what = $what.Substring(0, 90) + '...' }
            New-Gap 'Deviation' "$($row[0]) $($row[1])" "$what; corrected in: $(if ($last -and $last -ne '-') { $last } else { 'nothing named' })"
        }
    }
    foreach ($row in Get-TableRows (Get-Section $text '## 6. Open items')) {
        if ($row.Count -lt 4 -or $row[0] -eq 'Item') { continue }
        $state = $row[$row.Count - 1]
        if ($state -match 'Accepted by the owner') { continue }
        if ($state -notmatch $script:ClosedItem -or $state -match 'in part') {
            $what = $row[0]; if ($what.Length -gt 90) { $what = $what.Substring(0, 90) + '...' }
            New-Gap 'OpenItem' $row[2] "$what ($(($state -split '[(:]')[0].Trim()))"
        }
    }
}

# The matrix: tools/prism-studio-plan.py --check fails on an uncovered requirement, a stale matrix or an inconsistent plan.
function Test-Matrix([Parameter(Mandatory)] [string] $Tool, [string] $DesignRoot) {
    $arguments = @($Tool, '--check') + $(if ($DesignRoot) { @('--root', $DesignRoot) } else { @() })
    $output = & python @arguments 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { New-Gap 'Matrix' 'tools/prism-studio-plan.py' ($output.Trim() -replace '^prism-studio-plan: ', '') }
    $global:LASTEXITCODE = 0
}

# The version of the product and of its client.
function Get-ProductVersion([Parameter(Mandatory)] [string] $Root) {
    $node = ([xml](Get-Content (Join-Path $Root 'Directory.Build.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version')
    if ($node) { $node.InnerText.Trim() } else { '' }
}

# Versions set to the release (packages, images and assemblies from Directory.Build.props; the client's package.json), with no pre-release suffix.
function Test-ReleaseVersions([Parameter(Mandatory)] [string] $Root, [string] $Expected = '1.0.0') {
    $version = Get-ProductVersion $Root
    if ($version -ne $Expected) { New-Gap 'Version' 'Directory.Build.props' "Version is $version, not $Expected" }
    $client = Join-Path $Root 'src/Web/package.json'
    if (Test-Path $client) {
        $clientVersion = (Get-Content $client -Raw | ConvertFrom-Json).version
        if ($clientVersion -ne $Expected) { New-Gap 'Version' 'src/Web/package.json' "version is $clientVersion, not $Expected" }
    }
}

# The components' packages: from their releases, not the local feeds (Directory.Build.props, PrismComponentsSource).
function Test-ComponentsSource([Parameter(Mandatory)] [string] $Root) {
    $props = Get-Content (Join-Path $Root 'Directory.Build.props') -Raw
    $source = [regex]::Match($props, "<PrismComponentsSource[^>]*>([^<]+)</PrismComponentsSource>").Groups[1].Value
    if ($source -ne 'released') {
        New-Gap 'Components' 'PrismComponentsSource' "the packages of Prism Gateway, Prism AI Workflow and Prism-Agents come from build/feeds ($(if ($source) { $source } else { 'not set' })); the release takes them from the components' releases"
    }
}

# The packed projects (Directory.Build.props, PrismStudioPackages) and their folders.
function Get-PackedProjects([Parameter(Mandatory)] [string] $Root) {
    $props = Get-Content (Join-Path $Root 'Directory.Build.props') -Raw
    $names = @([regex]::Match($props, '<PrismStudioPackages>([^<]*)</PrismStudioPackages>').Groups[1].Value -split ';' | Where-Object { $_ })
    $projects = @(Get-ChildItem (Join-Path $Root 'src') -Recurse -Filter *.csproj | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' })
    foreach ($name in $names) {
        [pscustomobject]@{ Name = $name; Folder = ($projects | Where-Object BaseName -eq $name | Select-Object -First 1)?.DirectoryName }
    }
}

# The public API of each packed assembly recorded as the release's baseline: PublicAPI.Shipped.txt with members, PublicAPI.Unshipped.txt empty.
# And openapi/v1.json frozen as version 1: the baseline openapi/v1.0.0.json, which ApiBaselineTests (openapi-check) holds v1.json to.
function Test-ApiBaselines([Parameter(Mandatory)] [string] $Root) {
    foreach ($project in Get-PackedProjects $Root) {
        if (-not $project.Folder) { New-Gap 'Api' $project.Name 'no project folder'; continue }
        $shipped = Join-Path $project.Folder 'PublicAPI.Shipped.txt'
        $unshipped = Join-Path $project.Folder 'PublicAPI.Unshipped.txt'
        if (-not (Test-Path $shipped)) { New-Gap 'Api' $project.Name 'no PublicAPI.Shipped.txt: python build/scripts/api-baseline.py --packed --ship'; continue }
        $pending = @(Get-Content $unshipped -ErrorAction SilentlyContinue | Where-Object { $_.Trim() -and $_ -ne '#nullable enable' })
        if ($pending.Count -gt 0) { New-Gap 'Api' $project.Name "$($pending.Count) member(s) in PublicAPI.Unshipped.txt not in the baseline: python build/scripts/api-baseline.py --packed --ship" }
    }
    if (-not (Test-Path (Join-Path $Root 'openapi/v1.0.0.json'))) { New-Gap 'Api' 'openapi/v1.0.0.json' 'the frozen description of version 1 is missing' }
}

# The signing step's key: a certificate for the packages (PRISM_STUDIO_SIGNING_CERTIFICATE, a .pfx, with PRISM_STUDIO_SIGNING_PASSWORD) and a key for
# the images (COSIGN_KEY, a cosign key reference, with COSIGN_PASSWORD).
function Get-SigningKeys {
    [pscustomobject]@{
        Packages = [bool]$env:PRISM_STUDIO_SIGNING_CERTIFICATE -and (Test-Path -LiteralPath ($env:PRISM_STUDIO_SIGNING_CERTIFICATE ?? ''))
        Images   = [bool]$env:COSIGN_KEY
    }
}

function Test-SigningConfigured([object] $Keys = (Get-SigningKeys)) {
    if (-not $Keys.Packages) { New-Gap 'Signing' 'packages' 'no signing certificate (PRISM_STUDIO_SIGNING_CERTIFICATE): the packages would be unsigned' }
    if (-not $Keys.Images) { New-Gap 'Signing' 'images' 'no signing key (COSIGN_KEY): the images would be unsigned' }
}

# Every gap of the release, of every kind. Each input can be given, so that the tests can seed one gap at a time; build.ps1 gives the product's.
function Get-ReleaseGaps {
    param(
        [Parameter(Mandatory)] [string] $Root,
        [Parameter(Mandatory)] [string] $Design,
        [Parameter(Mandatory)] [string] $Tool,
        [string] $Ledger = (Join-Path $Root 'TestResults/ledger'),
        [string] $Records = (Join-Path $Root 'TestResults/records'),
        [string] $Commit,
        [Nullable[bool]] $Clean,
        [object[]] $Steps = @(Get-ReleaseSteps),
        [AllowEmptyCollection()] [string[]] $NotReady = @(),
        [AllowEmptyCollection()] [object[]] $Packages,
        [AllowEmptyCollection()] [string[]] $Allowed,
        [object] $SigningKeys = (Get-SigningKeys),
        [switch] $Quick,
        [scriptblock] $Runner
    )
    $state = Get-TreeState -Root $Root
    if (-not $PSBoundParameters.ContainsKey('Commit')) { $Commit = $state.Commit }
    if ($null -eq $Clean) { $Clean = $state.Clean }
    if (-not $Clean) { New-Gap 'Tree' 'git status' 'the working tree has uncommitted changes: a release is checked at a commit' }
    Test-ReleaseSteps -Ledger $Ledger -Commit $Commit -Steps $Steps -NotReady $NotReady -Quick:$Quick -Runner $Runner
    Test-SuiteEvidence -Records $Records -Writers @(Get-EvidenceWriters -Root $Root)
    Test-ReleaseRecords -Design $Design
    Test-StatusForRelease -Path (Join-Path $Design 'implementation/STATUS.md')
    Test-Matrix -Tool $Tool -DesignRoot $Design
    if ($null -eq $Allowed) { $Allowed = @(Read-AllowList (Join-Path $Root 'build/prerelease.allow.txt')) }
    if ($null -ne $Packages) {
        foreach ($problem in @(Test-PrereleasePackages -Packages $Packages -Allowed $Allowed)) { New-Gap 'Prerelease' ($problem -split ' ')[0] $problem }
    }
    Test-ReleaseVersions -Root $Root
    Test-ComponentsSource -Root $Root
    Test-ApiBaselines -Root $Root
    Test-SigningConfigured -Keys $SigningKeys
}

function Write-ReleaseGaps([AllowEmptyCollection()] [object[]] $Gaps) {
    if ($Gaps.Count -eq 0) { Write-Host 'Release check: no gap. The release criteria hold; tagging is the owner''s.'; return }
    Write-Host "Release check: $($Gaps.Count) gap(s)."
    foreach ($group in ($Gaps | Group-Object Kind)) {
        Write-Host "  $($group.Name) ($($group.Count))"
        foreach ($gap in $group.Group) { Write-Host "    $($gap.Item): $($gap.Detail)" }
    }
}

# The software bill of materials (CycloneDX 1.6, JSON) of what the release ships: the packages of the resolved graph that a source or host project
# uses, and the npm packages the client's bundle carries, with their licences. Its time is the commit's and its serial number a hash of its content,
# so that one commit gives the same file wherever it is made.
function New-Sbom {
    param(
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $NuGet,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Npm,
        [Parameter(Mandatory)] [string] $Revision,
        [Parameter(Mandatory)] [DateTimeOffset] $Time
    )
    $components = [System.Collections.Generic.List[object]]::new()
    foreach ($p in ($NuGet | Sort-Object Id, Version -Unique)) {
        $component = [ordered]@{ type = 'library'; 'bom-ref' = "pkg:nuget/$($p.Id)@$($p.Version)"; name = $p.Id; version = $p.Version; purl = "pkg:nuget/$($p.Id)@$($p.Version)" }
        if ($p.Licence) { $component.licenses = @(if ($p.Licence -match '^[A-Za-z0-9.+-]+$' -and $p.Licence -notmatch '^LicenseRef') { @{ license = @{ id = $p.Licence } } } else { @{ expression = $p.Licence } }) }
        $components.Add($component)
    }
    foreach ($p in ($Npm | Sort-Object Id, Version -Unique)) {
        $purl = "pkg:npm/$(($p.Id -replace '^@', '%40'))@$($p.Version)"
        $component = [ordered]@{ type = 'library'; 'bom-ref' = $purl; name = $p.Id; version = $p.Version; purl = $purl }
        if ($p.Licence) { $component.licenses = @(@{ expression = $p.Licence }) }
        $components.Add($component)
    }
    $bom = [ordered]@{
        bomFormat    = 'CycloneDX'
        specVersion  = '1.6'
        serialNumber = ''
        version      = 1
        metadata     = [ordered]@{
            timestamp = $Time.UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ')
            component = [ordered]@{
                type = 'application'; 'bom-ref' = "pkg:generic/prism-ai-studio@$Version"; name = 'Prism AI Studio'; version = $Version
                licenses = @(@{ license = @{ id = 'Apache-2.0' } })
                properties = @(@{ name = 'vcs:revision'; value = $Revision })
            }
        }
        components   = $components
    }
    $body = $bom | ConvertTo-Json -Depth 8
    $hash = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($body))
    $bom.serialNumber = 'urn:uuid:' + ([guid]::new([byte[]]$hash[0..15])).ToString()
    return ($bom | ConvertTo-Json -Depth 8)
}

# Writes artifacts/sbom/prism-studio-<version>.cdx.json from the product's resolved graph and the client's lock file.
function Write-Sbom {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Solution)
    $packagesRoot = $env:NUGET_PACKAGES ?? (Join-Path $HOME '.nuget/packages')
    $nuget = @(Get-ResolvedPackages -Solution $Solution | Where-Object { @($_.Projects | Where-Object { $_ -notmatch '[\\/]tests[\\/]' }).Count -gt 0 } | ForEach-Object {
            [pscustomobject]@{ Id = $_.Id; Version = $_.Version; Licence = (Get-PackageLicence -Id $_.Id -Version $_.Version -PackagesRoot $packagesRoot) }
        })
    $lock = Join-Path $Root 'src/Web/package-lock.json'
    $npm = @(if (Test-Path $lock) { Get-NpmPackages -LockFile $lock | Where-Object { -not $_.Dev } })
    $revision = (git -C $Root rev-parse HEAD 2>$null) ?? ''
    $epoch = [long]((git -C $Root log -1 --format=%ct 2>$null) ?? '0')
    $version = Get-ProductVersion $Root
    $text = New-Sbom -Version $version -NuGet $nuget -Npm $npm -Revision $revision -Time ([DateTimeOffset]::FromUnixTimeSeconds($epoch))
    $folder = New-Item -ItemType Directory -Force (Join-Path $Root 'artifacts/sbom')
    $path = Join-Path $folder "prism-studio-$version.cdx.json"
    [System.IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n") + "`n")
    Write-Host "SBOM: $($nuget.Count) NuGet and $($npm.Count) npm component(s) in $path"
    return $path
}

# The packages made reproducible (T12.7): NuGet stamps the entries it writes itself (the manifest, the relationships, the content types and the
# core properties) with the time of packing, so every entry of each package takes the commit's time instead; their content is already the same
# from one build to the next (Deterministic, ContinuousIntegrationBuild).
function Set-PackageTimes {
    param([Parameter(Mandatory)] [string] $Folder, [Parameter(Mandatory)] [DateTimeOffset] $Time)
    Add-Type -AssemblyName System.IO.Compression
    # A zip entry holds a local time from 1980 on, at two-second steps.
    $when = [DateTimeOffset]::new([math]::Max($Time.UtcDateTime.Ticks, [DateTime]::new(1980, 1, 2).Ticks), [TimeSpan]::Zero)
    foreach ($package in @(Get-ChildItem $Folder -Include *.nupkg, *.snupkg -Recurse -File)) {
        $archive = [System.IO.Compression.ZipFile]::Open($package.FullName, [System.IO.Compression.ZipArchiveMode]::Update)
        try { foreach ($entry in $archive.Entries) { $entry.LastWriteTime = $when } }
        finally { $archive.Dispose() }
    }
}

# The signing step: the packages in artifacts/packages with the certificate, the images with cosign, when a key is configured; otherwise each is
# reported unsigned. Writes artifacts/signatures.txt either way. No key is ever made here.
function Invoke-ReleaseSigning {
    param([Parameter(Mandatory)] [string] $Root, [string[]] $Images = @(), [object] $Keys = (Get-SigningKeys))
    $lines = [System.Collections.Generic.List[string]]::new()
    $packages = @(Get-ChildItem (Join-Path $Root 'artifacts/packages') -Filter *.nupkg -ErrorAction SilentlyContinue)
    if ($Keys.Packages) {
        foreach ($package in $packages) {
            dotnet nuget sign $package.FullName --certificate-path $env:PRISM_STUDIO_SIGNING_CERTIFICATE --certificate-password $env:PRISM_STUDIO_SIGNING_PASSWORD `
                --timestamper ($env:PRISM_STUDIO_TIMESTAMPER ?? 'http://timestamp.digicert.com') --overwrite | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Signing $($package.Name) failed." }
            $lines.Add("signed   $($package.Name)")
        }
    }
    else { foreach ($package in $packages) { $lines.Add("unsigned $($package.Name) (no PRISM_STUDIO_SIGNING_CERTIFICATE)") } }
    foreach ($image in $Images) {
        if ($Keys.Images) {
            cosign sign --yes --key $env:COSIGN_KEY $image | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Signing $image failed." }
            $lines.Add("signed   $image")
        }
        else { $lines.Add("unsigned $image (no COSIGN_KEY)") }
    }
    if ($packages.Count -eq 0 -and $Images.Count -eq 0) { $lines.Add('nothing to sign: run ./build.ps1 pack (and images) first') }
    New-Item -ItemType Directory -Force (Join-Path $Root 'artifacts') | Out-Null
    $lines | Set-Content (Join-Path $Root 'artifacts/signatures.txt') -Encoding utf8
    $lines | ForEach-Object { Write-Host "  $_" }
    $global:LASTEXITCODE = 0
}

Export-ModuleMember -Function *
