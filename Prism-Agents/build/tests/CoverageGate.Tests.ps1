# Pester 3 tests of the coverage gate (build/scripts/Gates.psm1). Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Gates.psm1') -Force

function New-CoberturaReport([string] $Path, [hashtable] $Packages) {
    $packagesXml = foreach ($name in $Packages.Keys) {
        $classes = foreach ($file in $Packages[$name].Keys) {
            $lines = foreach ($number in $Packages[$name][$file].Keys) {
                $spec = $Packages[$name][$file][$number]
                if ($spec -is [array]) { "<line number=`"$number`" hits=`"$($spec[0])`" branch=`"True`" condition-coverage=`"50% ($($spec[1])/$($spec[2]))`" />" }
                else { "<line number=`"$number`" hits=`"$spec`" />" }
            }
            "<class name=`"C`" filename=`"$file`"><lines>$($lines -join '')</lines></class>"
        }
        "<package name=`"$name`"><classes>$($classes -join '')</classes></package>"
    }
    Set-Content -LiteralPath $Path -Value "<?xml version=`"1.0`"?><coverage><packages>$($packagesXml -join '')</packages></coverage>"
}

Describe 'Get-CoverageThresholds' {
    It 'holds the core packages to 90% of lines and 80% of branches, and an adapter to 80% and 70%' {
        $t = Get-CoverageThresholds -Projects 'Prism.Agents', 'Prism.Agents.Abstractions', 'Prism.Agents.Testing'
        $t['Prism.Agents'].Lines | Should Be 0.90
        $t['Prism.Agents.Abstractions'].Branches | Should Be 0.80
        $t['Prism.Agents.Testing'].Lines | Should Be 0.80
        $t['Prism.Agents.Testing'].Branches | Should Be 0.70
    }
}

Describe 'Merge-Coverage' {
    It 'counts a line as covered when any report hit it, and keeps the most branches covered' {
        New-CoberturaReport "$TestDrive/a.xml" @{ 'Prism.Agents' = @{ 'C:\src\A.cs' = @{ 1 = 1; 2 = 0; 3 = @(1, 1, 2) } } }
        New-CoberturaReport "$TestDrive/b.xml" @{ 'Prism.Agents' = @{ 'C:\src\A.cs' = @{ 1 = 0; 2 = 4; 3 = @(1, 2, 2) } } }
        $row = Get-CoverageSummary -Merged (Merge-Coverage -Reports "$TestDrive/a.xml", "$TestDrive/b.xml")
        $row.Covered | Should Be 3
        $row.Valid | Should Be 3
        $row.BranchesCovered | Should Be 2
        $row.Branches | Should Be 2
    }

    It 'leaves generated code out of the measure' {
        New-CoberturaReport "$TestDrive/g.xml" @{ 'Prism.Agents' = @{ 'C:\src\obj\Debug\Gen.g.cs' = @{ 1 = 0 }; 'C:\src\B.cs' = @{ 1 = 1 } } }
        $row = Get-CoverageSummary -Merged (Merge-Coverage -Reports "$TestDrive/g.xml")
        $row.Valid | Should Be 1
    }
}

Describe 'Test-CoverageThresholds' {
    It 'fails a report under the threshold and names the project, for lines and for branches' {
        $summary = @(
            [pscustomobject]@{ Package = 'Prism.Agents'; Rate = 0.89; BranchRate = 0.79 },
            [pscustomobject]@{ Package = 'Prism.Agents.Testing'; Rate = 0.80; BranchRate = 0.70 })
        $problems = @(Test-CoverageThresholds -Summary $summary -Thresholds (Get-CoverageThresholds -Projects 'Prism.Agents', 'Prism.Agents.Testing'))
        $problems.Count | Should Be 2
        $problems[0] | Should Match '^Prism\.Agents: 89[.,]0\s?% of lines covered, below the threshold of 90\s?%$'
        $problems[1] | Should Match '^Prism\.Agents: 79[.,]0\s?% of branches covered, below the threshold of 80\s?%$'
    }

    It 'fails a project with no report' {
        $problems = @(Test-CoverageRecorded -Summary @() -Thresholds (Get-CoverageThresholds -Projects 'Prism.Agents'))
        $problems | Should Be 'Prism.Agents: no coverage was recorded'
    }
}

Describe 'Test-ChangedLineCoverage' {
    It 'fails a changed line without coverage, and names it' {
        New-CoberturaReport "$TestDrive/c.xml" @{ 'Prism.Agents' = @{ 'C:/w/src/A.cs' = @{ 10 = 1; 11 = 0; 12 = 1 } } }
        $merged = Merge-Coverage -Reports "$TestDrive/c.xml"
        $changed = Get-ChangedLines -Diff @('+++ b/src/A.cs', '@@ -9,0 +10,3 @@') -Root 'C:/w'
        $result = Test-ChangedLineCoverage -Merged $merged -Changed $changed
        $result.Passed | Should Be $false
        $result.Missed | Should Be 'C:/w/src/A.cs:11'
    }

    It 'passes when every changed coverable line is covered' {
        New-CoberturaReport "$TestDrive/d.xml" @{ 'Prism.Agents' = @{ 'C:/w/src/A.cs' = @{ 10 = 1 } } }
        $result = Test-ChangedLineCoverage -Merged (Merge-Coverage -Reports "$TestDrive/d.xml") -Changed (Get-ChangedLines -Diff @('+++ b/src/A.cs', '@@ -1 +10 @@') -Root 'C:/w')
        $result.Passed | Should Be $true
    }
}
