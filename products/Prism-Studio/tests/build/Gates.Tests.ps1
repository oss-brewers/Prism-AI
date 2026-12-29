# Tests of the gates (T0.2): each fails on a seeded violation. Pester 3: Invoke-Pester tests/build.
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
Import-Module (Join-Path $root 'build/scripts/Gates.psm1') -Force

Describe 'the coverage gate' {
    $thresholds = Get-CoverageThresholds -Path (Join-Path $root 'build/coverage-thresholds.json') -Projects 'Prism.Studio.Abstractions', 'Prism.Studio.Apps', 'Prism.Studio.Plugins.Channels.Slack'

    It 'takes the thresholds of document 00, section 5' {
        $thresholds['Prism.Studio.Abstractions'].Lines | Should Be 0.95
        $thresholds['Prism.Studio.Apps'].Lines | Should Be 0.85
        $thresholds['Prism.Studio.Plugins.Channels.Slack'].Branches | Should Be 0.70
    }

    It 'fails a project under its threshold' {
        $summary = @([pscustomobject]@{ Package = 'Prism.Studio.Apps'; Rate = 0.80; BranchRate = 0.90 })
        @(Test-CoverageThresholds -Summary $summary -Thresholds $thresholds).Count | Should Be 1
    }

    It 'passes a project at its threshold' {
        $summary = @([pscustomobject]@{ Package = 'Prism.Studio.Apps'; Rate = 0.85; BranchRate = 0.75 })
        @(Test-CoverageThresholds -Summary $summary -Thresholds $thresholds).Count | Should Be 0
    }

    It 'fails a project with no coverage recorded' {
        @(Test-CoverageRecorded -Summary @() -Thresholds $thresholds).Count | Should Be 3
    }

    It 'counts no project as a source project for the code that waits in its Received folder' {
        New-Item -ItemType Directory -Force (Join-Path $TestDrive 'src/Waiting/Received'), (Join-Path $TestDrive 'src/Live') | Out-Null
        Set-Content (Join-Path $TestDrive 'src/Waiting/Waiting.csproj') '<Project />'
        Set-Content (Join-Path $TestDrive 'src/Waiting/Received/Moved.cs') 'class Moved {}'
        Set-Content (Join-Path $TestDrive 'src/Live/Live.csproj') '<Project />'
        Set-Content (Join-Path $TestDrive 'src/Live/Own.cs') 'class Own {}'
        @(Get-SourceProjects -Root $TestDrive) | Should Be @('Live')
    }
}

Describe 'the licence gate' {
    It 'fails a licence not on the list' {
        $packages = @([pscustomobject]@{ Id = 'Some.Package'; Version = '1.0.0'; Licence = 'GPL-3.0-only'; Projects = @('src/X/X.csproj') })
        @(Test-Licences -Packages $packages -Allowed 'MIT', 'Apache-2.0').Count | Should Be 1
    }

    It 'allows a test-only package in test projects and nowhere else' {
        $tests = [pscustomobject]@{ Id = 'Coverage'; Version = '1.0.0'; Licence = 'LicenseRef-x'; Projects = @('tests/A.Tests/A.Tests.csproj') }
        $source = [pscustomobject]@{ Id = 'Coverage'; Version = '1.0.0'; Licence = 'LicenseRef-x'; Projects = @('src/A/A.csproj') }
        @(Test-Licences -Packages @($tests) -Allowed 'MIT' -TestOnly 'Coverage').Count | Should Be 0
        @(Test-Licences -Packages @($source) -Allowed 'MIT' -TestOnly 'Coverage').Count | Should Be 1
    }

    It "reads an npm package's SPDX expression: one of an OR, all of an AND" {
        Test-LicenceExpression -Expression '(MIT OR CC0-1.0)' -Allowed 'MIT' | Should Be $true
        Test-LicenceExpression -Expression 'MIT AND ISC AND BSD-3-Clause' -Allowed 'MIT', 'ISC', 'BSD-3-Clause' | Should Be $true
        Test-LicenceExpression -Expression 'MIT AND GPL-3.0-only' -Allowed 'MIT' | Should Be $false
        Test-LicenceExpression -Expression $null -Allowed 'MIT' | Should Be $false
    }

    It 'fails a shipped npm package with a licence not on the list, and only reports a build-only one' {
        $packages = @(
            [pscustomobject]@{ Id = 'shipped'; Version = '1.0.0'; Licence = 'GPL-3.0-only'; Dev = $false },
            [pscustomobject]@{ Id = 'react'; Version = '19.0.0'; Licence = 'MIT'; Dev = $false },
            [pscustomobject]@{ Id = 'tool'; Version = '1.0.0'; Licence = 'MPL-2.0'; Dev = $true })
        @(Test-NpmLicences -Packages $packages -Allowed 'MIT').Count | Should Be 1
        @(Test-NpmBuildOnlyLicences -Packages $packages -Allowed 'MIT') | Should Be 'MPL-2.0: tool'
    }
}

Describe 'the pre-release rule' {
    It 'fails a pre-release package that is not on the list' {
        $packages = @([pscustomobject]@{ Id = 'Some.Preview'; Version = '2.0.0-beta.1' })
        @(Test-PrereleasePackages -Packages $packages -Allowed 'PrismAI.Gateway*').Count | Should Be 1
    }

    It "passes the suite's own pre-release packages" {
        $packages = @([pscustomobject]@{ Id = 'PrismAI.Gateway.Abstractions'; Version = '1.0.0-alpha.1' }, [pscustomobject]@{ Id = 'Npgsql'; Version = '11.0.0' })
        @(Test-PrereleasePackages -Packages $packages -Allowed 'PrismAI.Gateway*').Count | Should Be 0
    }
}

Describe 'the secret scan' {
    It 'finds a Studio key and a private key, and ignores a marked fixture' {
        $file = [System.IO.Path]::GetTempFileName()
        try {
            $key = 'psk_' + 'abcdefgh' + '_' + ('x' * 32)
            Set-Content $file @("token = $key", '-----BEGIN PRIVATE KEY-----', "fixture = $key // secret-scan: fixture")
            @(Test-Secrets -Files $file).Count | Should Be 2
        }
        finally { Remove-Item $file }
    }
}

Describe 'the status gate' {
    It 'fails on a stale matrix' {
        $design = Resolve-Path (Join-Path $root '../../design/Prism-Studio')
        $tool = Resolve-Path (Join-Path $root '../../tools/prism-studio-plan.py')
        $copy = Join-Path ([System.IO.Path]::GetTempPath()) ("prism-studio-plan-" + [guid]::NewGuid().ToString('N'))
        try {
            Copy-Item $design $copy -Recurse
            Add-Content (Join-Path $copy 'implementation/14-traceability-matrix.md') 'A line the generator did not write.'
            & python $tool --check --root $copy 2>&1 | Out-Null
            $LASTEXITCODE | Should Not Be 0
        }
        finally { Remove-Item $copy -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
