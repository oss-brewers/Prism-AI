BeforeAll {
    . (Join-Path $PSScriptRoot '../../build/targets/_common.ps1')

    $solutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
    $context = @{ SolutionRoot = $solutionRoot; Project = $null; Projects = $null; Configuration = 'Release'; Changed = $false; Smoke = $false; Update = $false }
    $workflow = [System.IO.File]::ReadAllText((Join-Path $solutionRoot '../.github/workflows/nightly.yml'))
    $weekly = [System.IO.File]::ReadAllText((Join-Path $solutionRoot '../.github/workflows/mutation.yml'))
    $core = @((Get-Content -Raw (Join-Path $solutionRoot 'build/coverage-thresholds.json') | ConvertFrom-Json).groups.core.assemblies)

    # The values of a matrix list written one per line ("        suite:" and then "          - name").
    function Get-MatrixValues([string]$Name) {
        $list = [regex]::Match($workflow, "(?m)^ +${Name}:\r?\n((?: +- \S+\r?\n)+)")
        return @([regex]::Matches($list.Groups[1].Value, '- (\S+)') | ForEach-Object { $_.Groups[1].Value })
    }
}

Describe 'Get-NightlySuites' {
    It 'does not repeat ci-pr' {
        # D-R1-72: the run began with the whole of ci-pr, close to four hours, and was cancelled at its limit.
        $steps = @((Get-NightlySuites $context).Values | ForEach-Object { $_ })

        $steps.Name | Should -Not -Contain 'ci-pr'
    }

    It 'names only targets that exist' {
        foreach ($step in @((Get-NightlySuites $context).Values | ForEach-Object { $_ })) {
            Test-TargetAvailable $step.Name | Should -BeTrue -Because $step.Name
        }
    }

    It 'runs the whole end-to-end tier and every evaluation' {
        $suites = Get-NightlySuites (Copy-Context $context @{ Smoke = $true })

        $suites['e2e'][0].Context.Smoke | Should -BeFalse
        @($suites['eval'] | ForEach-Object { "$($_.Context.Project)" }) | Should -Be @('', 'qdrant', 'cjk', 'layout')
    }

    It 'does not hand the name of the suite to the targets as a project' {
        $suites = Get-NightlySuites (Copy-Context $context @{ Project = 'bench' })

        $suites['bench'][0].Context.Project | Should -BeNullOrEmpty
    }
}

Describe 'ci-nightly' {
    It 'refuses a suite it does not have, and names those it has' {
        $target = Join-Path $solutionRoot 'build/targets/ci-nightly.ps1'

        { & $target -Context (Copy-Context $context @{ Project = 'nothing' }) } | Should -Throw "*no nightly suite 'nothing'*conformance*mutation*"
    }
}

Describe 'mutation' {
    It 'finds no API marked for evaluation allowed in .editorconfig for a core project' {
        # D-R1-75: Stryker compiles a project without .editorconfig, took such an API for a compile error, and ended
        # the mutation of two projects before it began. Their files allow it themselves, with a #pragma.
        $thresholds = Get-Content -Raw (Join-Path $solutionRoot 'build/coverage-thresholds.json') | ConvertFrom-Json
        $core = @($thresholds.groups.core.assemblies | ForEach-Object { [regex]::Escape($_) }) -join '|'
        $sections = [System.IO.File]::ReadAllText((Join-Path $solutionRoot '.editorconfig')) -split '(?m)^(?=\[)'

        $sections | Where-Object { $_ -match "\A\[[^\r\n]*src/[^\r\n]*/($core)/" -and $_ -match '(?m)^dotnet_diagnostic\.(?!CA|IDE|CS|RS|SA)[A-Z]+\d+\.severity\s*=\s*none' } |
            Should -BeNullOrEmpty
    }

    It 'allows the tests a minute more than they took without a mutant' {
        # D-R1-74: Stryker counts a test run it stops as a mutant caught, and stopped slow ones after five seconds.
        $settings = Get-Content -Raw (Join-Path $solutionRoot 'build/stryker-config.json') | ConvertFrom-Json

        $settings.'stryker-config'.'additional-timeout' | Should -BeGreaterOrEqual 60000
        Get-Content -Raw (Join-Path $solutionRoot 'build/targets/mutation.ps1') | Should -Match "'--config-file', .*stryker-config\.json"
    }
}

Describe 'nightly.yml' {
    It 'has a job for every suite' {
        # Mutation has a job for each core project instead of one for all of them.
        $expected = @((Get-NightlySuites $context).Keys | Where-Object { $_ -ne 'mutation' })

        Get-MatrixValues 'suite' | Should -Be $expected
    }

    It 'has a mutation job for every core project, from the weekly baseline' {
        # D-R1-100: each night tests what changed since the weekly run of every mutant.
        Get-MatrixValues 'project' | Should -Be $core
        $workflow | Should -Match '(?s)\n  mutation:.*needs: mutation-baseline\b.*COVERAGE_BASE: \$\{\{ needs\.mutation-baseline\.outputs\.commit \}\}.*fetch-depth: 0.*name: mutation-baseline\s+run-id:.*build\.ps1 mutation -Project \$\{\{ matrix\.project \}\} -Changed'
    }

    It 'keeps the package cache out of the changes a mutation run reads' {
        # D-R1-105: Stryker's diff since a commit holds the files of the workspace that git does not ignore, and the package
        # cache the workflows keep there filled the memory of the mutation run of every changed project.
        $workflow | Should -Match 'NUGET_PACKAGES: \$\{\{ github\.workspace \}\}/\.nuget/packages'
        git -C (Join-Path $solutionRoot '..') check-ignore -q -- .nuget/packages/any/1.0.0/any.nupkg
        $LASTEXITCODE | Should -Be 0
    }

    It 'judges the mutation of whole projects, after every job, on the baseline and the changes' {
        $workflow | Should -Match '(?s)\n  mutation-gate:.*needs: \[mutation-baseline, mutation\].*path: Prism-RAG/artifacts/mutation-baseline.*build\.ps1 mutation -Check'
    }

    It 'gives no job more than the six hours of a hosted runner' {
        foreach ($limit in [regex]::Matches($workflow, 'timeout-minutes: (\d+)')) {
            [int]$limit.Groups[1].Value | Should -BeLessThan 360
        }
    }
}

Describe 'mutation.yml' {
    It 'has a job for every part of every core project' {
        # D-R1-85: a part without a job would be missing from the gate, and a project without one would not be tested.
        $jobs = @([regex]::Matches($weekly, '- \{ project: (\S+), part: (\d+)-of-(\d+) \}') |
                ForEach-Object { [pscustomobject]@{ Project = $_.Groups[1].Value; Number = [int]$_.Groups[2].Value; Of = [int]$_.Groups[3].Value } })

        @($jobs.Project | Select-Object -Unique) | Should -Be $core
        foreach ($project in ($jobs | Group-Object Project)) {
            $project.Group.Number | Should -Be @(1..$project.Group[0].Of) -Because $project.Name
            @($project.Group.Of | Select-Object -Unique).Count | Should -Be 1 -Because $project.Name
        }
    }

    It 'judges whole projects after every part, and keeps the reports for the nightly runs whatever the gate finds' {
        $weekly | Should -Match '(?s)\n  mutation-gate:.*needs: mutation\b.*name: mutation-baseline\s+path: Prism-RAG/artifacts/mutation/\*\*/mutation-report\.json.*build\.ps1 mutation -Check'
    }

    It 'gives no job more than the six hours of a hosted runner' {
        foreach ($limit in [regex]::Matches($weekly, 'timeout-minutes: (\d+)')) {
            [int]$limit.Groups[1].Value | Should -BeLessThan 360
        }
    }
}
