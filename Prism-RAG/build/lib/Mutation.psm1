# The arithmetic of the mutation gate, kept apart from the target that runs Stryker so that it can be tested: how a
# project is divided into parts, what the reports of the parts add up to, and whether the result can be believed.

Set-StrictMode -Version Latest

# A run with fewer harmless mutants than this says too little about them.
$script:LeastHarmless = 20

# The share of harmless mutants a sound run may count as caught: a few are, by a test that fails now and then.
$script:MostCaught = 0.25

<# Reads "2-of-4" into its two numbers. #>
function ConvertTo-MutationPart {
    param([Parameter(Mandatory)][string]$Value)

    if ($Value -notmatch '^(\d+)-of-(\d+)$' -or [int]$Matches[1] -lt 1 -or [int]$Matches[1] -gt [int]$Matches[2]) {
        throw "'$Value' is not a part. Give it as 2-of-4: the second of four."
    }
    return [pscustomobject]@{ Number = [int]$Matches[1]; Of = [int]$Matches[2] }
}

<#
    Divides files (objects with a Path and a Length) into parts of about the same size and returns the paths of one of
    them: the largest file first, each to the part that has least. The same files always give the same parts, so that jobs
    on different machines take a part each without talking to one another.
#>
function Select-MutationPart {
    param([Parameter(Mandatory)][object[]]$Files, [Parameter(Mandatory)][int]$Number, [Parameter(Mandatory)][int]$Of)

    $sizes = [long[]]::new($Of)
    $paths = [string[]]@($Files | ForEach-Object { $_.Path })
    $lengths = [long[]]@($Files | ForEach-Object { -$_.Length })
    # By size, and files of one size by name, compared as ordinals so that no culture changes the order.
    $order = [System.Linq.Enumerable]::ToArray([System.Linq.Enumerable]::Range(0, $paths.Length))
    [array]::Sort($order, [System.Comparison[int]] {
            param($a, $b)
            $bySize = $lengths[$a].CompareTo($lengths[$b])
            if ($bySize -ne 0) { return $bySize }
            return [string]::CompareOrdinal($paths[$a], $paths[$b])
        })

    $chosen = [System.Collections.Generic.List[string]]::new()
    foreach ($index in $order) {
        $lightest = [array]::IndexOf($sizes, [System.Linq.Enumerable]::Min($sizes))
        $sizes[$lightest] += -$lengths[$index]
        if ($lightest -eq $Number - 1) { $chosen.Add($paths[$index]) }
    }
    return , $chosen.ToArray()
}

function Read-MutationReport {
    param([Parameter(Mandatory)][string]$Path)

    return [System.IO.File]::ReadAllText($Path) | ConvertFrom-Json -AsHashtable -Depth 100
}

<#
    Adds up the mutants of the reports of one project: its only report, or one for each part. A mutant outside the part of
    its report is "Ignored" there and is counted by the part it belongs to.

    Harmless counts the mutants tested that turn "ConfigureAwait(false)" into "ConfigureAwait(true)". The hosts have no
    synchronisation context, so such a mutant changes nothing and no test can notice it. They are left out of the score
    and of the other counts (the owner's decision of 2026-12-15, D-R1-74), and counted here for what they tell about the
    run: when many are "caught", the tests fail, or are stopped, whatever the mutant is.
#>
function Measure-Mutation {
    param([Parameter(Mandatory)][System.Collections.IDictionary[]]$Reports)

    $count = @{ Killed = 0; Timeout = 0; Survived = 0; NoCoverage = 0 }
    $harmless = 0
    $harmlessCaught = 0
    foreach ($report in $Reports) {
        foreach ($file in $report['files'].Values) {
            $lines = $null
            foreach ($mutant in $file['mutants']) {
                $status = $mutant['status']
                if (-not $count.ContainsKey($status)) { continue }
                $isHarmless = $false
                if ($mutant['mutatorName'] -eq 'Boolean mutation') {
                    if ($null -eq $lines) { $lines = $file['source'] -split "`n" }
                    $start = $mutant['location']['start']
                    $before = $lines[$start['line'] - 1].Substring(0, $start['column'] - 1)
                    $isHarmless = $before.EndsWith('ConfigureAwait(', [System.StringComparison]::Ordinal)
                }
                if (-not $isHarmless) { $count[$status]++; continue }
                if ($status -eq 'NoCoverage') { continue }
                $harmless++
                if ($status -ne 'Survived') { $harmlessCaught++ }
            }
        }
    }

    $caught = $count.Killed + $count.Timeout
    $all = $caught + $count.Survived + $count.NoCoverage
    return [pscustomobject]@{
        Killed         = $count.Killed
        Timeout        = $count.Timeout
        Survived       = $count.Survived
        NoCoverage     = $count.NoCoverage
        Harmless       = $harmless
        HarmlessCaught = $harmlessCaught
        Score          = if ($all -eq 0) { $null } else { 100.0 * $caught / $all }
    }
}

<# Why a project does not pass, or nothing when it does. #>
function Get-MutationProblem {
    param([Parameter(Mandatory)][object]$Measured, [Parameter(Mandatory)][double]$BreakAt)

    if ($null -eq $Measured.Score) { return 'no mutant was tested' }
    if ($Measured.Harmless -ge $script:LeastHarmless -and $Measured.HarmlessCaught / $Measured.Harmless -gt $script:MostCaught) {
        return "the score is not valid: $($Measured.HarmlessCaught) of $($Measured.Harmless) mutants that change nothing (ConfigureAwait) count as caught, so the tests failed or were stopped whatever the mutant was (D-R1-83)"
    }
    if ($Measured.Score -lt $BreakAt) { return "below $BreakAt %" }
    return $null
}

Export-ModuleMember -Function ConvertTo-MutationPart, Select-MutationPart, Read-MutationReport, Measure-Mutation, Get-MutationProblem
