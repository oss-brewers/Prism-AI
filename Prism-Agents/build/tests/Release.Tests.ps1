# Pester 3 tests of release engineering (build/scripts/Release.psm1, WP-9.6): versions and tags, the API baseline at a release, the
# vulnerability gate with its exceptions, the listings of dotnet list package, the release notes and the provenance record.
# Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Release.psm1') -Force

Describe 'Get-ReleaseVersionFromTag' {
    It 'reads the version of an agents-v tag, with or without refs/tags' {
        Get-ReleaseVersionFromTag 'agents-v1.2.3' | Should Be '1.2.3'
        Get-ReleaseVersionFromTag 'refs/tags/agents-v1.0.0-rc.1' | Should Be '1.0.0-rc.1'
    }

    It 'refuses a tag of another component or a version that is not semantic' {
        foreach ($tag in 'gateway-v1.0.0', 'agents-v1.2', 'agents-v01.2.3', 'agents-v1.2.3+build.5') {
            $threw = $false
            try { Get-ReleaseVersionFromTag $tag | Out-Null } catch { $threw = $true }
            "$tag refused: $threw" | Should Be "$tag refused: True"
        }
    }
}

Describe 'Compare-SemVer' {
    It 'orders versions as semantic versioning does, pre-releases below their release' {
        $ordered = '1.0.0-alpha', '1.0.0-alpha.1', '1.0.0-alpha.beta', '1.0.0-beta', '1.0.0-beta.2', '1.0.0-beta.11', '1.0.0-rc.1', '1.0.0', '1.0.1', '1.10.0', '2.0.0'
        for ($i = 0; $i -lt $ordered.Count - 1; $i++) {
            Compare-SemVer $ordered[$i] $ordered[$i + 1] | Should Be -1
            Compare-SemVer $ordered[$i + 1] $ordered[$i] | Should Be 1
        }
        Compare-SemVer '1.2.3-rc.1' '1.2.3-rc.1' | Should Be 0
    }
}

Describe 'Get-PreviousRelease' {
    $tags = 'agents-v0.9.0', 'agents-v1.0.0-rc.1', 'agents-v1.0.0', 'gateway-v3.0.0', 'agents-v1.1.0', 'agents-vnext'

    It 'takes the highest release tag below the version, ignoring other tags' {
        Get-PreviousRelease -Version '1.1.0' -Tags $tags | Should Be '1.0.0'
        Get-PreviousRelease -Version '1.0.0' -Tags $tags | Should Be '1.0.0-rc.1'
        Get-PreviousRelease -Version '2.0.0' -Tags $tags | Should Be '1.1.0'
    }

    It 'has none for the first release' {
        Get-PreviousRelease -Version '0.9.0' -Tags $tags | Should BeNullOrEmpty
        Get-PreviousRelease -Version '1.0.0' -Tags @() | Should BeNullOrEmpty
    }
}

Describe 'Get-RemovedApi' {
    $previous = '#nullable enable', 'A.M() -> void', 'A.N() -> void', 'B'

    It 'finds a member gone from Shipped and one marked *REMOVED* in Unshipped' {
        $removed = @(Get-RemovedApi -PreviousShipped $previous -Shipped @('#nullable enable', 'A.M() -> void', 'B') -Unshipped @('#nullable enable', '*REMOVED*B', 'C'))
        $removed -join ',' | Should Be 'A.N() -> void,B'
    }

    It 'finds nothing when every shipped member is still listed, in Shipped or Unshipped' {
        @(Get-RemovedApi -PreviousShipped $previous -Shipped @('#nullable enable', 'A.M() -> void') -Unshipped @('A.N() -> void', 'B', 'C')).Count | Should Be 0
    }
}

Describe 'Test-ReleaseVersion' {
    It 'needs a major version for a breaking change' {
        $problems = @(Test-ReleaseVersion -Version '1.1.0' -PreviousVersion '1.0.0' -RemovedApi @('A.N() -> void'))
        $problems.Count | Should Be 1
        $problems[0] | Should Match 'breaking change that needs a new major version'
        @(Test-ReleaseVersion -Version '2.0.0' -PreviousVersion '1.0.0' -RemovedApi @('A.N() -> void')).Count | Should Be 0
        @(Test-ReleaseVersion -Version '2.0.0-rc.1' -PreviousVersion '1.4.2' -RemovedApi @('A.N() -> void')).Count | Should Be 0
    }

    It 'allows a breaking change in a minor version below 1.0, as semantic versioning does' {
        @(Test-ReleaseVersion -Version '0.3.0' -PreviousVersion '0.2.5' -RemovedApi @('A')).Count | Should Be 0
        @(Test-ReleaseVersion -Version '0.2.6' -PreviousVersion '0.2.5' -RemovedApi @('A')).Count | Should Be 1
    }

    It 'refuses a version that is not above the previous release, or not semantic' {
        @(Test-ReleaseVersion -Version '1.0.0' -PreviousVersion '1.0.0')[0] | Should Match 'not above the previous release'
        @(Test-ReleaseVersion -Version '1.0.0-rc.1' -PreviousVersion '1.0.0')[0] | Should Match 'not above the previous release'
        @(Test-ReleaseVersion -Version 'v1')[0] | Should Match 'not a semantic version'
    }

    It 'refuses a stable version whose API is still unshipped, and lets a pre-release have one' {
        @(Test-ReleaseVersion -Version '1.0.0' -UnshippedApi @('X: A.M() -> void'))[0] | Should Match 'run build.ps1 api-ship'
        @(Test-ReleaseVersion -Version '1.0.0-rc.1' -UnshippedApi @('X: A.M() -> void')).Count | Should Be 0
        @(Test-ReleaseVersion -Version '1.0.0').Count | Should Be 0
    }
}

Describe 'Get-ShippedApi' {
    It 'moves the unshipped entries to Shipped, sorted, takes out the removed ones and leaves Unshipped with its header' {
        $next = Get-ShippedApi -Shipped @('#nullable enable', 'B.M() -> void', 'Old') -Unshipped @('#nullable enable', 'A.N() -> int', '*REMOVED*Old', 'B.M() -> void')
        $next.Shipped -join '|' | Should Be '#nullable enable|A.N() -> int|B.M() -> void'
        $next.Unshipped -join '|' | Should Be '#nullable enable'
    }
}

Describe 'Test-VulnerabilityFindings' {
    $high = [pscustomobject]@{ Id = 'Lib'; Version = '1.0.0'; Package = 'Lib 1.0.0'; Severity = 'High'; Advisory = 'https://github.com/advisories/GHSA-1' }
    $moderate = [pscustomobject]@{ Id = 'Other'; Version = '2.0.0'; Package = 'Other 2.0.0'; Severity = 'Moderate'; Advisory = 'https://github.com/advisories/GHSA-2' }
    $today = [DateTime]'2026-12-23'

    It 'blocks a High finding with no exception, and lets a Moderate one pass' {
        $v = Test-VulnerabilityFindings -Findings @($high, $moderate) -Exceptions @() -Today $today
        @($v.Blocking).Count | Should Be 1
        $v.Blocking[0].Package | Should Be 'Lib 1.0.0'
    }

    It 'lets an excepted finding pass until its exception expires' {
        $exception = [pscustomobject]@{ package = 'Lib'; advisory = 'https://github.com/advisories/GHSA-1'; reason = 'not reachable'; expires = '2027-01-31'; approvedBy = 'owner' }
        $v = Test-VulnerabilityFindings -Findings @($high) -Exceptions @($exception) -Today $today
        @($v.Blocking).Count | Should Be 0
        @($v.Excepted).Count | Should Be 1
        $later = Test-VulnerabilityFindings -Findings @($high) -Exceptions @($exception) -Today ([DateTime]'2027-02-01')
        @($later.Blocking).Count | Should Be 1
        $later.Problems[0] | Should Match 'expired on 2027-01-31'
    }

    It 'reports an exception without an expiry or an approver' {
        $v = Test-VulnerabilityFindings -Findings @($high) -Exceptions @([pscustomobject]@{ package = 'Lib'; advisory = 'https://github.com/advisories/GHSA-1'; reason = 'x' }) -Today $today
        @($v.Blocking).Count | Should Be 1
        $v.Problems[0] | Should Match 'lacks expires, approvedBy'
    }
}

Describe 'The listings of dotnet list package' {
    $json = @'
{ "version": 1, "projects": [
  { "path": "C:/w/consumers/A/A.csproj", "frameworks": [ { "framework": "net11.0",
      "topLevelPackages": [ { "id": "PrismAI.Agents", "requestedVersion": "1.0.0", "resolvedVersion": "1.0.0" } ],
      "transitivePackages": [ { "id": "Npgsql", "resolvedVersion": "10.0.4", "vulnerabilities": [ { "severity": "Critical", "advisoryurl": "https://github.com/advisories/GHSA-x" } ] } ] } ] },
  { "path": "C:/w/consumers/B/B.csproj" } ] }
'@

    It 'reads the packages of every project, with the projects that use them' {
        $packages = @(ConvertFrom-PackageListing -Json $json -Root 'C:/w')
        $packages.Count | Should Be 2
        $packages[1].Id | Should Be 'Npgsql'
        $packages[1].Projects[0] | Should Match 'consumers[\\/]A[\\/]A\.csproj'
    }

    It 'reads the vulnerabilities, with their severity and advisory' {
        $found = @(ConvertFrom-VulnerabilityListing -Json $json)
        $found.Count | Should Be 1
        $found[0].Package | Should Be 'Npgsql 10.0.4'
        $found[0].Severity | Should Be 'Critical'
    }
}

Describe 'Test-NoticesCover' {
    It 'names a third-party package of the graph that the notices do not list at its version' {
        $notices = 'Third-party packages of Prism-Agents', '', 'Npgsql 10.0.4 - PostgreSQL', 'Polly 8.0.0 - BSD-3-Clause'
        $graph = @([pscustomobject]@{ Id = 'Npgsql'; Version = '10.0.4' }, [pscustomobject]@{ Id = 'Polly'; Version = '8.1.0' }, [pscustomobject]@{ Id = 'PrismAI.Gateway'; Version = '1.0.0' })
        @(Test-NoticesCover -Notices $notices -Packages $graph) -join ',' | Should Be 'Polly 8.1.0 is not in THIRD-PARTY-NOTICES.txt'
    }
}

Describe 'New-ReleaseNotes' {
    $status = @'
# Implementation Status

## 3. Work packages

### Phase 0 — Foundations and proofs

| WP | Title | Size | Depends on | Status |
|---|---|---|---|---|
| 0.1 | Repository, solution and build files | S | — | Done — every target passes |
| 0.2 | The pipeline and its gates | M | 0.1 | In review — waits for the pipeline |
| 0.3 | The abstractions | L | 0.1 | Not started |

## 4. Deviations

| Date | WP | The plan or the design said | What was done, and why | Corrected in |
|---|---|---|---|---|
| 2026-11-30 | 0.1 | Old thing | An earlier change | Plan 00 |
| 2026-12-23 | 0.2 | ReportGenerator | Gates.psm1 merges coverage | Plan 00 §4 |
'@
    Set-Content "$TestDrive/STATUS.md" $status

    It 'lists the work packages by status and every deviation' {
        $notes = New-ReleaseNotes -StatusPath "$TestDrive/STATUS.md" -Version '1.0.0-rc.1' -Commit 'abc1234' -Date '2026-12-23'
        $notes | Should Match '# Prism-Agents 1\.0\.0-rc\.1'
        $notes | Should Match '1 done, 1 in review, 1 not done, of 3'
        $notes | Should Match '- WP-0\.1 Repository, solution and build files'
        $notes | Should Match '- 2026-11-30, WP-0\.1: An earlier change'
        $notes | Should Match '- 2026-12-23, WP-0\.2: Gates\.psm1 merges coverage'
    }

    It 'keeps only the deviations since the previous release, and warns of open work in a stable release' {
        $notes = New-ReleaseNotes -StatusPath "$TestDrive/STATUS.md" -Version '1.0.0' -PreviousVersion '1.0.0-rc.1' -Since '2026-12-01'
        $notes | Should Not Match 'An earlier change'
        $notes | Should Match 'since 1\.0\.0-rc\.1'
        $notes | Should Match 'Warning:\*\* 2 work package'
    }
}

Describe 'New-ProvenanceStatement' {
    It 'records each artefact with its SHA-256, the commit and the builder' {
        Set-Content "$TestDrive/a.nupkg" 'one' -NoNewline
        $s = New-ProvenanceStatement -Artifacts @("$TestDrive/a.nupkg") -Version '1.0.0' -Commit 'deadbeef' -Repository 'https://example.invalid/r.git' -Builder 'local'
        $s.subject[0].name | Should Be 'a.nupkg'
        $s.subject[0].digest.sha256 | Should Be '7692c3ad3540bb803c020b3aee66cd8887123234ea0c6e7143c0add73ff431ed'
        $s.predicate.buildDefinition.resolvedDependencies[0].digest.gitCommit | Should Be 'deadbeef'
        $s.predicate.buildDefinition.externalParameters.tag | Should Be 'agents-v1.0.0'
    }
}

Describe 'Initialize-ConsumerFolder' {
    It 'keeps the consumer out of the build settings and feeds of Prism-Agents, with the packages under test mapped to their folder' {
        Initialize-ConsumerFolder -Path "$TestDrive/c1" -PackagesFeed "$TestDrive/packages" -SuiteFeed "$TestDrive/suite"
        (Get-Content "$TestDrive/c1/Directory.Packages.props" -Raw) | Should Match '<ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>'
        Test-Path "$TestDrive/c1/Directory.Build.props" | Should Be $true
        [xml] $config = Get-Content "$TestDrive/c1/nuget.config" -Raw
        @($config.configuration.packageSources.add).Count | Should Be 3
        @($config.configuration.packageSourceMapping.packageSource | Where-Object key -eq 'prism-agents')[0].package.pattern -join ',' | Should Be 'PrismAI.Agents,PrismAI.Agents.*'
    }

    It 'uses one source when the packages under test are in the suite''s feed, as NuGet takes one source per folder' {
        Initialize-ConsumerFolder -Path "$TestDrive/c2" -PackagesFeed "$TestDrive/feed" -SuiteFeed "$TestDrive/feed/"
        [xml] $config = Get-Content "$TestDrive/c2/nuget.config" -Raw
        @($config.configuration.packageSources.add).Count | Should Be 2
        @($config.configuration.packageSourceMapping.packageSource | Where-Object key -eq 'prism-agents')[0].package.pattern -join ',' | Should Match 'PrismAI.Agents.\*,PrismAI.Gateway'
    }
}
