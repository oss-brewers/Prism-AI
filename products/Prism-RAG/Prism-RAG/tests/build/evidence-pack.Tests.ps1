BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/EvidencePack.psm1') -Force

    function New-Link([string]$Control, [string]$Project, [string]$Class, [string[]]$Categories, [string]$Method = $null) {
        return [pscustomobject]@{ control = $Control; project = $Project; class = $Class; method = $Method; categories = $Categories }
    }
}

Describe 'Grouping the linked tests' {
    It 'runs the classes of the tiers the pack runs, once each, and names the target of the others' {
        $links = @(
            New-Link 'PC-01' 'PrismRag.Security.Tests' 'PrismRag.Security.Tests.IsolationSuiteTests' @('Security')
            New-Link 'PC-02' 'PrismRag.Security.Tests' 'PrismRag.Security.Tests.IsolationSuiteTests' @('Security')
            New-Link 'PC-29' 'PrismRag.E2E.Tests' 'PrismRag.E2E.Tests.Release.RestoreDrillTests' @('Release')
            New-Link 'PC-20' 'PrismRag.Platform.Tests' 'PrismRag.Platform.Tests.ComplianceScenarioTests' @('Component', 'Integration')
        )

        $groups = @(Group-LinkedTest -Links $links)

        $groups.Count | Should -Be 3
        ($groups | Where-Object Project -EQ 'PrismRag.Security.Tests').Run | Should -Be @('PrismRag.Security.Tests.IsolationSuiteTests')
        ($groups | Where-Object Project -EQ 'PrismRag.Platform.Tests').Run | Should -Be @('PrismRag.Platform.Tests.ComplianceScenarioTests')
        $e2e = $groups | Where-Object Project -EQ 'PrismRag.E2E.Tests'
        $e2e.Run.Count | Should -Be 0
        $e2e.Elsewhere[0].Target | Should -Be 'test-release'
    }

    It 'has nothing to group without links' {
        @(Group-LinkedTest -Links @()).Count | Should -Be 0
    }
}

Describe 'Reading test reports' {
    It 'reads each result with its class and sums them by class' {
        $trx = Join-Path $TestDrive 'r.trx'
        Set-Content -LiteralPath $trx -Value @'
<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testId="a" testName="One" outcome="Passed" />
    <UnitTestResult testId="b" testName="Two" outcome="Failed" />
    <UnitTestResult testId="c" testName="Three" outcome="NotExecuted" />
  </Results>
  <TestDefinitions>
    <UnitTest id="a" name="One"><TestMethod className="N.Alpha" name="One" /></UnitTest>
    <UnitTest id="b" name="Two"><TestMethod className="N.Alpha" name="Two" /></UnitTest>
    <UnitTest id="c" name="Three"><TestMethod className="N.Beta" name="Three" /></UnitTest>
  </TestDefinitions>
</TestRun>
'@

        $results = @(Read-TrxResult -Path $trx)
        $byClass = Measure-ClassResult -Results $results

        $results.Count | Should -Be 3
        $results[0].Class | Should -Be 'N.Alpha'
        $byClass['N.Alpha'].Passed | Should -Be 1
        $byClass['N.Alpha'].Failed | Should -Be 1
        $byClass['N.Beta'].NotRun | Should -Be 1
    }
}

Describe 'The results of the controls' {
    It 'says for each link whether it passed, failed, was not run, or is run by another gate' {
        $links = @(
            New-Link 'PC-01' 'P.Tests' 'N.Alpha' @('Security')
            New-Link 'PC-02' 'P.Tests' 'N.Gamma' @('Unit') 'Works'
            New-Link 'PC-03' 'E.Tests' 'N.Drill' @('Release')
            New-Link 'PC-04' 'P.Tests' 'N.Missing' @('Unit')
        )
        $byClass = @{
            'N.Alpha' = [pscustomobject]@{ Class = 'N.Alpha'; Passed = 1; Failed = 1; NotRun = 0 }
            'N.Gamma' = [pscustomobject]@{ Class = 'N.Gamma'; Passed = 3; Failed = 0; NotRun = 1 }
        }

        $table = Format-ControlResult -Links $links -ByClass $byClass

        $table | Should -Match '\| PC-01 \| `N.Alpha` \(P.Tests\) \| Security \| \*\*failed\*\* \(1 of 2\) \|'
        $table | Should -Match '\| PC-02 \| `N.Gamma.Works` \(P.Tests\) \| Unit \| passed \(3, 1 skipped\) \|'
        $table | Should -Match '\| PC-03 \| `N.Drill` \(E.Tests\) \| Release \| run by `test-release`, not by the pack \|'
        $table | Should -Match '\| PC-04 \| `N.Missing` \(P.Tests\) \| Unit \| \*\*no result\*\* \|'
    }
}

Describe 'The files of the pack' {
    It 'says which are present, which a skipped writer could not write, and which a writer that ran did not write' {
        $pack = Join-Path $TestDrive 'files'
        New-Item -ItemType Directory -Force (Join-Path $pack 'data-flow') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $pack 'data-flow/egress-observed.json'), '{}')
        $writers = [ordered]@{
            'data-flow/egress-observed.json'     = 'EgressInventoryTests'
            'data-flow/data-flow-inventory.json' = 'DataFlowInventoryTests'
            'controls/linked-tests.json'         = 'EvidencePackBuildTests'
            'retention/deletion-reports.json'    = 'DeletionCheckTests'
        }
        $byClass = @{
            'N.Security.EgressInventoryTests'     = [pscustomobject]@{ Class = 'N.Security.EgressInventoryTests'; Passed = 1; Failed = 0; NotRun = 0 }
            'N.Compliance.DataFlowInventoryTests' = [pscustomobject]@{ Class = 'N.Compliance.DataFlowInventoryTests'; Passed = 0; Failed = 0; NotRun = 5 }
            'N.Compliance.EvidencePackBuildTests' = [pscustomobject]@{ Class = 'N.Compliance.EvidencePackBuildTests'; Passed = 2; Failed = 0; NotRun = 4 }
        }

        $states = @(Get-PackFileState -Pack $pack -Writers $writers -ByClass $byClass)

        $states.State | Should -Be @('present', 'skipped', 'missing', 'skipped')
        $states[2].Writer | Should -Be 'EvidencePackBuildTests'
    }

    It 'expects exactly the files the writers write, and none of the retired audit and retention parts' {
        $builder = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../build/targets/evidence-pack.ps1'))
        $expected = [regex]::Match($builder, '\$expectedFiles\s*=\s*@\(([^)]*)\)').Groups[1].Value
        $listed = @([regex]::Matches($expected, "'([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        $written = @([regex]::Matches([regex]::Match($builder, '(?s)\$writers = \[ordered\]@\{(.*?)\r?\n\}').Groups[1].Value, "'([^']+)'\s*=") | ForEach-Object { $_.Groups[1].Value })

        $listed | Should -Be $written
        $listed | Should -Not -Contain 'audit/audit-sample.jsonl'
        $listed | Should -Not -Contain 'retention/deletion-reports.json'
    }
}

Describe 'The manifest' {
    It 'lists every file but itself with its SHA-256, under the commit' {
        $folder = Join-Path $TestDrive 'pack'
        New-Item -ItemType Directory -Force (Join-Path $folder 'audit') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $folder 'audit/a.txt'), 'abc')
        [System.IO.File]::WriteAllText((Join-Path $folder 'manifest.json'), '{}')

        $manifest = New-EvidenceManifest -Folder $folder -Release @{ Commit = '0123456789abcdef'; Describe = 'v5.0.0'; Created = '2026-12-08T00:00:00Z' } | ConvertFrom-Json

        $manifest.commit | Should -Be '0123456789abcdef'
        @($manifest.files).Count | Should -Be 1
        $manifest.files[0].path | Should -Be 'audit/a.txt'
        $manifest.files[0].sha256 | Should -Be 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
    }
}
