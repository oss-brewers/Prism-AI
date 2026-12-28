# Helpers of the compliance evidence pack (WP-10.7; C7.6): which linked tests the pack runs, what their reports say,
# which of its files the tests wrote, and the pack's own index and manifest. The target build/targets/evidence-pack.ps1
# uses them; tests/build/evidence-pack.Tests.ps1 tests them.

Set-StrictMode -Version Latest

# The tiers the pack runs on the machine that builds it. The others have gates of their own, which need deployed images,
# a browser or a dedicated environment: their tests are listed with the target that runs them.
$script:RunnableTiers = @('Unit', 'Component', 'Integration', 'Security', 'Conformance')
$script:TierTargets = @{
    E2E     = 'test-e2e'
    Release = 'test-release'
    Perf    = 'test-load'
    Load    = 'test-load'
    Soak    = 'test-soak'
    Scale   = 'test-scale'
    Chaos   = 'test-chaos'
    Eval    = 'test-eval'
    Live    = 'the Live tier'
}

<#
    Groups the linked tests (the controls/linked-tests.json that EvidencePackBuildTests writes) by test project: the
    classes the pack runs, and the classes of tiers it does not run with the target that does.
#>
function Group-LinkedTest {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Links)

    $groups = [ordered]@{}
    foreach ($link in $Links | Sort-Object { $_.project }, { $_.class }) {
        $tiers = @($link.categories)
        $runnable = @($tiers | Where-Object { $_ -in $script:RunnableTiers }).Count -gt 0 -or $tiers.Count -eq 0
        if (-not $groups.Contains($link.project)) {
            $groups[$link.project] = [pscustomobject]@{ Project = $link.project; Run = [System.Collections.Generic.List[string]]::new(); Elsewhere = [System.Collections.Generic.List[object]]::new() }
        }

        $group = $groups[$link.project]
        if ($runnable) {
            if (-not $group.Run.Contains($link.class)) { $group.Run.Add($link.class) }
        }
        elseif (-not @($group.Elsewhere | Where-Object { $_.Class -eq $link.class }).Count) {
            $target = @($tiers | ForEach-Object { $script:TierTargets[$_] } | Where-Object { $_ }) | Select-Object -First 1
            $group.Elsewhere.Add([pscustomobject]@{ Class = $link.class; Tiers = ($tiers -join ', '); Target = ($target ?? 'its own gate') })
        }
    }

    return @($groups.Values)
}

<#
    Reads a TRX report: each test's class, name and outcome. The test platform writes the class in the test's definition and
    the outcome in its result, joined by the test's id.
#>
function Read-TrxResult {
    param([Parameter(Mandatory)][string]$Path)

    [xml]$trx = [System.IO.File]::ReadAllText($Path)
    $namespace = @{ t = 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010' }
    $definitions = @{}
    foreach ($node in Select-Xml -Xml $trx -XPath '//t:UnitTest' -Namespace $namespace) {
        $method = $node.Node.SelectSingleNode('*[local-name()="TestMethod"]')
        $definitions[$node.Node.id] = [pscustomobject]@{ Class = $method.className; Name = $method.name }
    }

    foreach ($node in Select-Xml -Xml $trx -XPath '//t:UnitTestResult' -Namespace $namespace) {
        $definition = $definitions[$node.Node.testId]
        [pscustomobject]@{
            Class   = if ($definition) { $definition.Class } else { '' }
            Name    = if ($definition) { $definition.Name } else { $node.Node.testName }
            Outcome = $node.Node.outcome
        }
    }
}

<# Sums test results by class: how many passed, failed and were not run. #>
function Measure-ClassResult {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Results)

    $byClass = @{}
    foreach ($result in $Results) {
        if (-not $byClass.ContainsKey($result.Class)) { $byClass[$result.Class] = [pscustomobject]@{ Class = $result.Class; Passed = 0; Failed = 0; NotRun = 0 } }
        $entry = $byClass[$result.Class]
        switch ($result.Outcome) {
            'Passed' { $entry.Passed++ }
            'Failed' { $entry.Failed++ }
            default { $entry.NotRun++ }
        }
    }

    return $byClass
}

<#
    The results of the controls: one row per control with each linked test's result, read from the linked tests and the
    results by class. A test of a tier the pack does not run says which target runs it.
#>
function Format-ControlResult {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Links,
        [Parameter(Mandatory)][hashtable]$ByClass
    )

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('| Control | Test | Tiers | Result |')
    $lines.Add('|---|---|---|---|')
    foreach ($link in $Links) {
        $name = if ($link.method) { "$($link.class).$($link.method)" } else { $link.class }
        $tiers = @($link.categories) -join ', '
        $result = if ($ByClass.ContainsKey($link.class)) {
            $entry = $ByClass[$link.class]
            if ($entry.Failed -gt 0) { "**failed** ($($entry.Failed) of $($entry.Passed + $entry.Failed + $entry.NotRun))" }
            elseif ($entry.Passed -gt 0) { "passed ($($entry.Passed)$(if ($entry.NotRun) { ", $($entry.NotRun) skipped" }))" }
            else { "not run ($($entry.NotRun) skipped)" }
        }
        elseif (@(@($link.categories) | Where-Object { $_ -in $script:RunnableTiers }).Count -eq 0 -and @($link.categories).Count -gt 0) {
            $target = @(@($link.categories) | ForEach-Object { $script:TierTargets[$_] } | Where-Object { $_ }) | Select-Object -First 1
            "run by ``$($target ?? 'its own gate')``, not by the pack"
        }
        else { '**no result**' }
        $lines.Add("| $($link.control) | ``$name`` ($($link.project)) | $tiers | $result |")
    }

    return ($lines -join "`n") + "`n"
}

<#
    The state of each file the pack's tests write: present; skipped, when no test of the class that writes it ran (every
    one was skipped or it has no result), which the pack states as a part it cannot show; or missing, when the writer ran
    and the file is not there, which is a failure. The writers are named by class; the results by class carry the full
    name, so a writer matches the class of that name in any namespace.
#>
function Get-PackFileState {
    param(
        [Parameter(Mandatory)][string]$Pack,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Writers,
        [Parameter(Mandatory)][hashtable]$ByClass
    )

    foreach ($file in $Writers.Keys) {
        $writer = $Writers[$file]
        $results = @($ByClass.Values | Where-Object { $_.Class -eq $writer -or $_.Class.EndsWith(".$writer") })
        $ran = @($results | Where-Object { $_.Passed + $_.Failed -gt 0 }).Count -gt 0
        $state = if (Test-Path -LiteralPath (Join-Path $Pack $file)) { 'present' } elseif ($ran) { 'missing' } else { 'skipped' }
        [pscustomobject]@{ File = $file; Writer = $writer; State = $state }
    }
}

<# The manifest of the pack: every file with its size and SHA-256, so that a copy can be checked against it. #>
function New-EvidenceManifest {
    param([Parameter(Mandatory)][string]$Folder, [Parameter(Mandatory)][hashtable]$Release)

    $root = (Resolve-Path -LiteralPath $Folder).Path
    $files = Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Name -ne 'manifest.json' } | Sort-Object FullName | ForEach-Object {
        [ordered]@{
            path   = [System.IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/')
            bytes  = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }

    return [ordered]@{
        format  = 'prismrag.evidence-pack'
        version = 1
        commit  = $Release.Commit
        release = $Release.Describe
        created = $Release.Created
        files   = @($files)
    } | ConvertTo-Json -Depth 5
}

Export-ModuleMember -Function Group-LinkedTest, Read-TrxResult, Measure-ClassResult, Format-ControlResult, Get-PackFileState, New-EvidenceManifest
