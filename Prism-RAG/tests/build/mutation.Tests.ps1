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
