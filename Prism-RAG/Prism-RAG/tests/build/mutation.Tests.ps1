BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/Mutation.psm1') -Force

    # A report of one file with a ConfigureAwait mutant on each line, and one mutant of another kind before them.
    function New-Report([string[]]$Statuses, [string]$Other = 'Killed') {
        $line = '        await store.SaveAsync(flag: true).ConfigureAwait(false);'
        $mutants = @(@{ mutatorName = 'Boolean mutation'; status = $Other; location = @{ start = @{ line = 1; column = $line.IndexOf('true') + 1 } } })
        for ($i = 0; $i -lt $Statuses.Count; $i++) {
            $mutants += @{ mutatorName = 'Boolean mutation'; status = $Statuses[$i]; location = @{ start = @{ line = $i + 1; column = $line.IndexOf('false') + 1 } } }
        }
        return @{ files = @{ 'A.cs' = @{ source = (@($line) * [Math]::Max(1, $Statuses.Count)) -join "`n"; mutants = $mutants } } }
    }
}

Describe 'Select-MutationPart' {
    It 'puts every file in exactly one part, and the parts are of about the same size' {
        $files = @(1..40 | ForEach-Object { [pscustomobject]@{ Path = "F$_.cs"; Length = 100 * (1 + $_ % 7) } })

        $parts = @(1..4 | ForEach-Object { , (Select-MutationPart -Files $files -Number $_ -Of 4) })
        $sizes = @($parts | ForEach-Object { $part = $_; ($files | Where-Object { $_.Path -in $part } | Measure-Object Length -Sum).Sum })

        @($parts | ForEach-Object { $_ } | Sort-Object) | Should -Be @($files.Path | Sort-Object)
        ($sizes | Measure-Object -Maximum).Maximum - ($sizes | Measure-Object -Minimum).Minimum | Should -BeLessOrEqual 700
    }

    It 'gives the same part whatever the order of the files' {
        $files = @(1..20 | ForEach-Object { [pscustomobject]@{ Path = "F$_.cs"; Length = 100 * ($_ % 3) } })

        $expected = Select-MutationPart -Files $files -Number 2 -Of 3
        $turned = Select-MutationPart -Files @($files | Sort-Object Path -Descending) -Number 2 -Of 3

        $expected.Count | Should -BeGreaterThan 0
        $turned | Should -Be $expected
    }

    It 'refuses <Value>' -ForEach @(@{ Value = '0-of-4' }, @{ Value = '5-of-4' }, @{ Value = '2/4' }) {
        { ConvertTo-MutationPart $Value } | Should -Throw "*is not a part*"
    }
}

Describe 'mutation' {
    It 'keeps a mutant from using up the memory or the file watchers of the machine' {
        # D-R1-85: a runner was lost. D-R1-83: no host could start, and every later mutant counted as caught.
        $target = Get-Content -Raw (Join-Path $PSScriptRoot '../../build/targets/mutation.ps1')

        $target | Should -Match '(?m)^\$env:DOTNET_GCHeapHardLimit = '
        $target | Should -Match "(?m)^\`$env:DOTNET_hostBuilder__reloadConfigOnChange = 'false'"
    }
}

Describe 'Measure-Mutation' {
    It 'adds up the parts of a project, and leaves out what was not tested and what changes nothing' {
        $parts = @(
            (New-Report @('Survived', 'NoCoverage', 'Ignored')),
            (New-Report @('Killed', 'CompileError') -Other 'Timeout'),
            (New-Report @() -Other 'Survived'),
            (New-Report @() -Other 'NoCoverage'))

        $measured = Measure-Mutation $parts

        $measured.Killed, $measured.Timeout, $measured.Survived, $measured.NoCoverage | Should -Be 1, 1, 1, 1
        $measured.Harmless, $measured.HarmlessCaught | Should -Be 2, 1
        $measured.Score | Should -Be 50
    }
}

Describe 'Get-MutationProblem' {
    It 'refuses a run in which the harmless mutants were <Status>' -ForEach @(@{ Status = 'Killed' }, @{ Status = 'Timeout' }) {
        # D-R1-83: PrismRag.Agents passed at 94 % with every one of them killed. D-R1-74: PrismRag.Memory passed on time-outs.
        Get-MutationProblem (Measure-Mutation @(New-Report ((@($Status) * 19) + 'Survived'))) 70 | Should -BeLike 'the score is not valid: 19 of 20 *'
    }

    It 'believes a run in which a few of them were caught' {
        Get-MutationProblem (Measure-Mutation @(New-Report ((@('Killed') * 4) + (@('Survived') * 112)))) 1 | Should -BeNullOrEmpty
    }

    It 'says nothing about them in a project with hardly any' {
        Get-MutationProblem (Measure-Mutation @(New-Report (@('Killed') * 5))) 70 | Should -BeNullOrEmpty
    }

    It 'holds a project to the threshold' {
        $half = Measure-Mutation @((New-Report @()), (New-Report @() -Other 'Survived'))

        Get-MutationProblem $half 50 | Should -BeNullOrEmpty
        Get-MutationProblem $half 51 | Should -Be 'below 51 %'
    }

    It 'fails a project in which nothing was tested' {
        Get-MutationProblem (Measure-Mutation @(New-Report @('Ignored') -Other 'CompileError')) 70 | Should -Be 'no mutant was tested'
    }
}

Describe 'Merge-MutationReport' {
    BeforeAll {
        # A mutant at a line of a file, with a status.
        function New-Mutant([int]$Line, [string]$Status) {
            return @{ mutatorName = 'Equality mutation'; replacement = '!='; status = $Status; location = @{ start = @{ line = $Line; column = 5 }; end = @{ line = $Line; column = 7 } } }
        }
        # A report of a project under a root, with files given as path = @(source, mutants).
        function New-ProjectReport([string]$Root, [hashtable]$Files) {
            $entries = @{}
            foreach ($file in $Files.GetEnumerator()) { $entries["$Root/$($file.Key)"] = @{ source = $file.Value[0]; mutants = @($file.Value[1]) } }
            return @{ projectRoot = $Root; files = $entries }
        }
        function Get-Statuses([System.Collections.IDictionary]$Report, [string]$Path) {
            return @($Report['files'][$Path]['mutants'] | Sort-Object { $_['location']['start']['line'] } | ForEach-Object { $_['status'] })
        }
    }

    It 'takes from the baseline a mutant of an unchanged file that the later run did not test' {
        $baseline = New-ProjectReport '/runner/a/src/P' @{ 'A.cs' = @('text', @((New-Mutant 1 'Killed'), (New-Mutant 2 'Survived'))) }
        $latest = New-ProjectReport '/runner/b/src/P' @{ 'A.cs' = @('text', @((New-Mutant 1 'Ignored'), (New-Mutant 2 'Killed'))) }

        $merged = Merge-MutationReport -Baseline @($baseline) -Latest $latest

        Get-Statuses $merged 'A.cs' | Should -Be @('Killed', 'Killed') -Because 'the first takes the baseline; the second was tested again, as a test that covers it changed'
    }

    It 'takes a mutant of an unchanged file from the baseline when the later run does not list it' {
        $baseline = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('text', @((New-Mutant 1 'Survived'), (New-Mutant 2 'Killed'))) }
        $latest = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('text', @((New-Mutant 2 'Killed'))) }

        Get-Statuses (Merge-MutationReport -Baseline @($baseline) -Latest $latest) 'A.cs' | Should -Be @('Survived', 'Killed')
    }

    It 'takes a changed file from the later run alone' {
        $baseline = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('old text', @((New-Mutant 1 'Killed'), (New-Mutant 2 'Killed'))) }
        $latest = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('new text', @((New-Mutant 1 'Survived'))) }

        Get-Statuses (Merge-MutationReport -Baseline @($baseline) -Latest $latest) 'A.cs' | Should -Be @('Survived')
    }

    It 'drops a file removed since the baseline, and keeps a new one' {
        $baseline = New-ProjectReport '/r/src/P' @{ 'Gone.cs' = @('text', @((New-Mutant 1 'Survived'))) }
        $latest = New-ProjectReport '/r/src/P' @{ 'New.cs' = @('text', @((New-Mutant 1 'Killed'))) }

        $merged = Merge-MutationReport -Baseline @($baseline) -Latest $latest

        @($merged['files'].Keys) | Should -Be @('New.cs')
    }

    It 'finds a file in the part of the baseline that tested it' {
        # A part's report names the files of the other parts as well, with their mutants untested.
        $first = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('text', @((New-Mutant 1 'Ignored'))); 'B.cs' = @('text', @((New-Mutant 1 'Killed'))) }
        $second = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('text', @((New-Mutant 1 'Survived'))); 'B.cs' = @('text', @((New-Mutant 1 'Ignored'))) }
        $latest = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('text', @((New-Mutant 1 'Ignored'))); 'B.cs' = @('text', @((New-Mutant 1 'Ignored'))) }

        $merged = Merge-MutationReport -Baseline @($first, $second) -Latest $latest

        Get-Statuses $merged 'A.cs' | Should -Be @('Survived')
        Get-Statuses $merged 'B.cs' | Should -Be @('Killed')
    }

    It 'gives a score that counts the baseline and the changes' {
        $baseline = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('a', @((New-Mutant 1 'Killed'), (New-Mutant 2 'Killed'))); 'B.cs' = @('b', @((New-Mutant 1 'Survived'))) }
        $latest = New-ProjectReport '/r/src/P' @{ 'A.cs' = @('a', @((New-Mutant 1 'Ignored'), (New-Mutant 2 'Ignored'))); 'B.cs' = @('b2', @((New-Mutant 1 'Killed'))) }

        (Measure-Mutation @(Merge-MutationReport -Baseline @($baseline) -Latest $latest)).Score | Should -Be 100
    }
}

Describe 'mutation -Check' {
    BeforeAll {
        $target = Join-Path $PSScriptRoot '../../build/targets/mutation.ps1'
        $solutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $summary = $env:GITHUB_STEP_SUMMARY

        # A report of PrismRag.Fake with one file, A.cs, and a mutant on each line with the status given.
        function Write-FakeReport([string]$Folder, [string]$Source, [string[]]$Statuses) {
            $mutants = @(for ($i = 0; $i -lt $Statuses.Count; $i++) {
                    @{ mutatorName = 'Equality mutation'; replacement = '!='; status = $Statuses[$i]; location = @{ start = @{ line = $i + 1; column = 5 }; end = @{ line = $i + 1; column = 7 } } }
                })
            $report = @{ projectRoot = '/r/src/PrismRag.Fake'; files = @{ '/r/src/PrismRag.Fake/A.cs' = @{ source = $Source; mutants = $mutants } } }
            New-Item -ItemType Directory -Force -Path (Join-Path $Folder 'reports') | Out-Null
            [System.IO.File]::WriteAllText((Join-Path $Folder 'reports/mutation-report.json'), ($report | ConvertTo-Json -Depth 10))
        }
        function Invoke-Check([string]$Root) {
            & $target -Context @{ SolutionRoot = $solutionRoot; ArtifactsRoot = $Root; Check = $true; Project = 'PrismRag.Fake'; Projects = $null; Part = $null } 6>$null
        }
    }
    BeforeEach { $env:GITHUB_STEP_SUMMARY = $null }
    AfterAll { $env:GITHUB_STEP_SUMMARY = $summary }

    It 'judges a project on the baseline completed by the run of its changes' {
        # D-R1-100: the nightly run tests what changed since the weekly run of every mutant.
        $root = Join-Path $TestDrive 'merged'
        Write-FakeReport "$root/mutation-baseline/PrismRag.Fake/1-of-2" 'text' @('Killed', 'Survived', 'Ignored', 'Ignored')
        Write-FakeReport "$root/mutation-baseline/PrismRag.Fake/2-of-2" 'text' @('Ignored', 'Ignored', 'Killed', 'Survived')
        Write-FakeReport "$root/mutation/PrismRag.Fake" 'text' @('Ignored', 'Killed', 'Ignored', 'Killed')

        { Invoke-Check $root } | Should -Not -Throw
        Write-FakeReport "$root/mutation/PrismRag.Fake" 'text' @('Ignored', 'Ignored', 'Ignored', 'Ignored')
        { Invoke-Check $root } | Should -Throw '*PrismRag.Fake (below 70 %)*'
    }

    It 'takes the baseline alone for a project in which nothing changed, and fails one whose run left nothing' {
        $root = Join-Path $TestDrive 'unchanged'
        Write-FakeReport "$root/mutation-baseline/PrismRag.Fake" 'text' @('Killed', 'Killed', 'Killed', 'Survived')
        { Invoke-Check $root } | Should -Throw '*left no report*'

        New-Item -ItemType Directory -Force -Path "$root/mutation/PrismRag.Fake" | Out-Null
        Set-Content -LiteralPath "$root/mutation/PrismRag.Fake/unchanged-since.txt" -Value 'abc'
        { Invoke-Check $root } | Should -Not -Throw
    }

    It 'gives the commit to Stryker after a colon' {
        # "--since <commit>" is read as --since alone, which compares with master.
        Get-Content -Raw $target | Should -Match '"--since:\$base"'
    }
}
