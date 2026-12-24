# Pester 3 tests of the release check (build/scripts/Gates.psm1, Invoke-ReleaseCheck; WP-9.7). Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Gates.psm1') -Force

# A complete candidate in a folder of its own: a product root and a plan root as the repository lays them out, with one Must proved by a test
# class and one by a review, both work packages done, the test passed, the review signed, and every prerequisite released.
function New-Candidate([string] $Folder) {
    Remove-Item $Folder -Recurse -Force -ErrorAction SilentlyContinue
    $root = Join-Path $Folder 'agents'; $plan = Join-Path $Folder 'plan'
    foreach ($dir in 'tests/Sample.Tests/bin/Debug/net11.0', 'src/Sample', 'docs', 'build/release/records', 'results') { New-Item -ItemType Directory -Force (Join-Path $root $dir) | Out-Null }
    foreach ($dir in 'implementation', 'product/requirements') { New-Item -ItemType Directory -Force (Join-Path $plan $dir) | Out-Null }
    Set-Content (Join-Path $root 'Directory.Build.props') '<Project><PropertyGroup><PackageLicenseExpression>Apache-2.0</PackageLicenseExpression><PrismGatewayVersion>1.0.0</PrismGatewayVersion><PrismWorkflowVersion>1.0.0</PrismWorkflowVersion></PropertyGroup></Project>'
    Set-Content (Join-Path $root 'Directory.Packages.props') '<Project><ItemGroup><PackageVersion Include="PrismAI.RAG.Client" Version="1.0.0" /></ItemGroup></Project>'
    Set-Content (Join-Path $root 'nuget.config') '<configuration><packageSources><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>'
    Set-Content (Join-Path $root 'THIRD-PARTY-NOTICES.txt') 'notices'
    (Get-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt')).LastWriteTimeUtc = [DateTime]::UtcNow.AddMinutes(1)
    Set-Content (Join-Path $root 'tests/Sample.Tests/AlphaTests.cs') 'public sealed class AlphaTests { }'
    Set-Content (Join-Path $root 'tests/Sample.Tests/bin/Debug/net11.0/Prism.Agents.Sample.Tests.dll') 'compiled: AlphaTests'
    Set-Content (Join-Path $root 'docs/index.md') '# Docs'
    Set-Content (Join-Path $root 'build/release/records/extraction-review.md') "# The extraction record's review`n`nRequirement: PLT-11.`n`nSigned: the owner, 2026-12-24"
    Set-Results (Join-Path $root 'results') @(@{ Class = 'Sample.Tests.AlphaTests'; Test = 'It_works'; Outcome = 'Passed' })
    Set-Content (Join-Path $plan 'implementation/11-traceability-matrix.md') "| AGT-1 | Must | WP-1.1 | ``AlphaTests`` |`n| PLT-11 | Must | WP-0.8 | Review: the extraction record |"
    Set-Content (Join-Path $plan 'implementation/STATUS.md') "| 0.8 | Spikes | M | 0.1 | Done |`n| 1.1 | Definitions | M | 0.3 | Done |"
    Set-Content (Join-Path $plan 'implementation/01-phase-0-foundations.md') '### WP-0.8 - Spikes'
    Set-Content (Join-Path $plan 'implementation/02-phase-1-runtime.md') '### WP-1.1 - Definitions'
    Set-Content (Join-Path $plan 'product/requirements/system-requirements.md') "| AGT-1 | Definitions | Must |`n| PLT-11 | Extraction | Must |"
    [pscustomobject]@{ Root = $root; Plan = $plan; Results = (Join-Path $root 'results') }
}

# A TRX file of the given results, as a test executable's --report-xunit-trx writes it.
function Set-Results([string] $Folder, [object[]] $Tests) {
    $definitions = ''; $results = ''; $id = 0
    foreach ($test in $Tests) {
        $id++
        $definitions += "<UnitTest name=""$($test.Test)"" id=""$id""><TestMethod className=""$($test.Class)"" name=""$($test.Test)"" /></UnitTest>"
        $output = if ($test.ContainsKey('Reason')) { "<Output><StdOut>$($test.Reason)</StdOut></Output>" } else { '' }
        $results += "<UnitTestResult testId=""$id"" testName=""$($test.Test)"" outcome=""$($test.Outcome)"">$output</UnitTestResult>"
    }
    Set-Content (Join-Path $Folder 'candidate.trx') "<TestRun xmlns=""http://microsoft.com/schemas/VisualStudio/TeamTest/2010""><TestDefinitions>$definitions</TestDefinitions><Results>$results</Results></TestRun>"
}

function Invoke-Check($candidate) {
    @(Invoke-ReleaseCheck -Root $candidate.Root -PlanRoot $candidate.Plan -Results $candidate.Results -ReportPath (Join-Path $candidate.Root 'report.md'))
}

Describe 'Invoke-ReleaseCheck' {
    It 'passes a complete candidate, and writes the report' {
        $candidate = New-Candidate "$TestDrive/complete"
        $failures = @(Invoke-Check $candidate)
        $failures.Count | Should Be 0
        Get-Content (Join-Path $candidate.Root 'report.md') -Raw | Should Match 'Every check passed'
    }

    It 'fails a Must with no passing test' {
        $candidate = New-Candidate "$TestDrive/failed"
        Set-Results $candidate.Results @(@{ Class = 'Sample.Tests.AlphaTests'; Test = 'It_works'; Outcome = 'Failed' })
        $failures = @(Invoke-Check $candidate)
        ($failures -join "`n") | Should Match 'AlphaTests has no passing result'
        ($failures -join "`n") | Should Match 'It_works did not pass \(Failed\)'
    }

    It 'fails a named test class that does not exist' {
        $candidate = New-Candidate "$TestDrive/missing"
        Add-Content (Join-Path $candidate.Plan 'implementation/11-traceability-matrix.md') '| AGT-2 | Should | WP-1.1 | `BetaTests` |'
        Add-Content (Join-Path $candidate.Plan 'product/requirements/system-requirements.md') '| AGT-2 | Something | Should |'
        $failures = @(Invoke-Check $candidate)
        ($failures -join "`n") | Should Match 'The proving test BetaTests is not found \(needed by AGT-2 \(Should\)\)'
    }

    It 'fails a missing review record' {
        $candidate = New-Candidate "$TestDrive/unsigned"
        Set-Content (Join-Path $candidate.Root 'build/release/records/extraction-review.md') "Requirement: PLT-11.`n`nNot yet signed."
        $failures = @(Invoke-Check $candidate)
        $failures.Count | Should Be 1
        $failures[0] | Should Match 'PLT-11 has no signed record'
    }

    It 'fails a skipped test' {
        $candidate = New-Candidate "$TestDrive/skipped"
        Set-Results $candidate.Results @(@{ Class = 'Sample.Tests.AlphaTests'; Test = 'It_works'; Outcome = 'Passed' }, @{ Class = 'Sample.Tests.AlphaTests'; Test = 'Needs_a_prerequisite'; Outcome = 'NotExecuted' })
        $failures = @(Invoke-Check $candidate)
        $failures.Count | Should Be 1
        $failures[0] | Should Match 'Needs_a_prerequisite was skipped'
    }

    It 'passes a case a suite skips for a capability the implementation does not declare, and fails a skip for anything else' {
        $candidate = New-Candidate "$TestDrive/capability"
        Set-Results $candidate.Results @(@{ Class = 'Sample.Tests.AlphaTests'; Test = 'It_works'; Outcome = 'Passed' },
            @{ Class = 'Sample.Tests.AlphaTests'; Test = 'Sessions'; Outcome = 'NotExecuted'; Reason = 'the provider does not declare Sessions' },
            @{ Class = 'Sample.Tests.AlphaTests'; Test = 'Scope'; Outcome = 'NotExecuted'; Reason = 'the schema honours its scope for the runtime role' })
        $failures = @(Invoke-Check $candidate)
        $failures.Count | Should Be 1
        $failures[0] | Should Match 'Scope was skipped: the schema honours its scope'
        Get-Content (Join-Path $candidate.Root 'report.md') -Raw | Should Match '1 of the skips are a suite'
    }

    It 'fails a prerequisite pinned from the local feed, or at a pre-release' {
        $candidate = New-Candidate "$TestDrive/local"
        Set-Content (Join-Path $candidate.Root 'nuget.config') ('<configuration><packageSources><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /><add key="local-feed" value="build/local-feed" /></packageSources>' +
            '<packageSourceMapping><packageSource key="nuget.org"><package pattern="*" /></packageSource><packageSource key="local-feed"><package pattern="PrismAI.Gateway.*" /></packageSource></packageSourceMapping></configuration>')
        (Get-Content (Join-Path $candidate.Root 'Directory.Build.props') -Raw).Replace('<PrismGatewayVersion>1.0.0<', '<PrismGatewayVersion>1.0.0-alpha.1<') | Set-Content (Join-Path $candidate.Root 'Directory.Build.props')
        (Get-Item (Join-Path $candidate.Root 'THIRD-PARTY-NOTICES.txt')).LastWriteTimeUtc = [DateTime]::UtcNow.AddMinutes(1)
        $failures = @(Invoke-Check $candidate)
        $failures.Count | Should Be 2
        ($failures -join "`n") | Should Match 'PrismGatewayVersion is pinned at 1.0.0-alpha.1, a pre-release'
        ($failures -join "`n") | Should Match "PrismAI.Gateway.\* come from the local feed 'local-feed'"
    }

    It 'fails a Must whose work package is not done, and a candidate with no results' {
        $candidate = New-Candidate "$TestDrive/review"
        Set-Content (Join-Path $candidate.Plan 'implementation/STATUS.md') "| 0.8 | Spikes | M | 0.1 | Done |`n| 1.1 | Definitions | M | 0.3 | In review — not yet |"
        $failures = @(Invoke-ReleaseCheck -Root $candidate.Root -PlanRoot $candidate.Plan -ReportPath (Join-Path $candidate.Root 'report.md'))
        ($failures -join "`n") | Should Match 'AGT-1 traces to WP-1.1, which STATUS.md marks In review'
        ($failures -join "`n") | Should Match 'No test results of the candidate were given'
    }
}
