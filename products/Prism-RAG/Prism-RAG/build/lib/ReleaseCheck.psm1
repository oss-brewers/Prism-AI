# Helpers of the release check (C7.6): the requirements and their priorities, the rows of the traceability matrix, what
# a row names that the test tree does not have, the test classes of the tree, and the pre-release packages the shipped
# projects resolve. The target build/targets/release-check.ps1 uses them; tests/build/release-check.Tests.ps1 tests them.

Set-StrictMode -Version Latest

<#
    The priority of each requirement of the requirements document (products/Prism-RAG/design/product/requirements): a
    table row whose first cell is an identifier RAG-<AREA>-<n> and whose last cell is Must, Should or Could. A quality
    requirement, whose last cell names its verification, has no priority and is not returned.
#>
function Get-RequirementPriority {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Text)

    $priorities = [ordered]@{}
    foreach ($match in [regex]::Matches($Text, '(?m)^\|\s*(RAG-[A-Z]+-\d+)\s*\|.*\|\s*(Must|Should|Could)\s*\|\s*$')) {
        $priorities[$match.Groups[1].Value] = $match.Groups[2].Value
    }

    return $priorities
}

<#
    The rows of the traceability matrix (products/Prism-RAG/design/implementation/09-traceability-matrix.md): requirement,
    priority, state, work packages and proving tests, with the names the last cell quotes in backticks.
#>
function Get-TraceabilityRow {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Text)

    $rows = [ordered]@{}
    foreach ($match in [regex]::Matches($Text, '(?m)^\|\s*(RAG-[A-Z]+-\d+)\s*\|\s*([^|]*?)\s*\|\s*([^|]*?)\s*\|\s*([^|]*?)\s*\|\s*([^|]*?)\s*\|\s*$')) {
        $proof = $match.Groups[5].Value
        $rows[$match.Groups[1].Value] = [pscustomobject]@{
            Id       = $match.Groups[1].Value
            Priority = $match.Groups[2].Value
            State    = $match.Groups[3].Value
            Packages = $match.Groups[4].Value
            Proof    = $proof
            Names    = @([regex]::Matches($proof, '`([^`]+)`') | ForEach-Object { $_.Groups[1].Value })
        }
    }

    return $rows
}

<#
    What the matrix lacks for the Must requirements: a requirement without a row, a row without proof, and a name of the
    proof that the test tree does not have. A name ending in .Tests is a test project (PrismRag.<name>, or the name
    itself); a name that is one identifier is a test class (or a test file of a client); a conformance kit (TCK-...) is
    run by the conformance tier and not looked up here. Whether the tests pass is for the gates that run them.
#>
function Test-Traceability {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Priorities,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Rows,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Classes,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Projects)

    $classSet = [System.Collections.Generic.HashSet[string]]::new([string[]]$Classes, [System.StringComparer]::Ordinal)
    $projectSet = [System.Collections.Generic.HashSet[string]]::new([string[]]$Projects, [System.StringComparer]::Ordinal)
    foreach ($id in $Priorities.Keys | Where-Object { $Priorities[$_] -eq 'Must' }) {
        if (-not $Rows.Contains($id)) {
            "${id}: not in the traceability matrix"
            continue
        }

        $row = $Rows[$id]
        if ($row.Proof -match '^\s*(|—|-)\s*$') {
            "${id}: no proving test in the traceability matrix"
            continue
        }

        foreach ($name in $row.Names) {
            if ($name -like 'TCK-*') { continue }
            if ($name -match '\.Tests$') {
                if (-not ($projectSet.Contains($name) -or $projectSet.Contains("PrismRag.$name"))) { "${id}: no test project $name" }
            }
            elseif ($name -match '^[A-Za-z_]\w*$') {
                if (-not $classSet.Contains($name)) { "${id}: no test class $name" }
            }
        }
    }
}

<#
    The names of the test classes of the test tree: every class declared in a C# file under tests/, and every test file of
    a client under src/Clients (its name without .test.ts or .test.tsx). Build output and node_modules are left out.
#>
function Get-TestClassName {
    param([Parameter(Mandatory)][string]$SolutionRoot)

    $names = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $skip = '[\\/](bin|obj|node_modules)[\\/]'
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $SolutionRoot 'tests') -Recurse -Filter '*.cs' -File | Where-Object { $_.FullName -notmatch $skip }) {
        foreach ($match in [regex]::Matches([System.IO.File]::ReadAllText($file.FullName), '\bclass\s+([A-Za-z_]\w*)')) {
            [void]$names.Add($match.Groups[1].Value)
        }
    }

    $clients = Join-Path $SolutionRoot 'src/Clients'
    if (Test-Path -LiteralPath $clients) {
        foreach ($file in Get-ChildItem -LiteralPath $clients -Recurse -Include '*.test.ts', '*.test.tsx' -File | Where-Object { $_.FullName -notmatch $skip }) {
            [void]$names.Add(($file.Name -replace '\.test\.tsx?$', ''))
        }
    }

    return @($names)
}

<#
    The pre-release packages that projects resolve, from their packages.lock.json: each with its project, package and
    version, and whether build/PreviewAdapters.txt allows the project one (an optional adapter, ADR-019). Unlike the
    development gates (deps-check, PreviewDependencyTests), the suite's own packages (PrismAI.*) are not exempt: a release
    does not ship on a pre-release of Prism Gateway.
#>
function Get-PreReleaseDependency {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$LockFiles,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$AllowedProjects)

    foreach ($path in $LockFiles) {
        $project = Split-Path -Leaf (Split-Path -Parent $path)
        $document = [System.IO.File]::ReadAllText($path) | ConvertFrom-Json -AsHashtable
        $found = [ordered]@{}
        foreach ($framework in $document['dependencies'].Values) {
            foreach ($package in $framework.GetEnumerator()) {
                if ($package.Value['type'] -eq 'Project') { continue }
                $version = "$($package.Value['resolved'])"
                if ($version.Contains('-')) { $found["$($package.Key) $version"] = @($package.Key, $version) }
            }
        }

        foreach ($entry in $found.Values) {
            [pscustomobject]@{ Project = $project; Package = $entry[0]; Version = $entry[1]; Allowed = $project -in $AllowedProjects }
        }
    }
}

<#
    The relative links of Markdown documents that resolve to nothing: each as "<document>: <target>". Links to the web,
    to mail and to an anchor of the same page are not followed.
#>
function Find-BrokenLink {
    param([Parameter(Mandatory)][AllowEmptyCollection()][System.IO.FileInfo[]]$Documents)

    foreach ($document in $Documents) {
        $text = [System.IO.File]::ReadAllText($document.FullName)
        foreach ($link in [regex]::Matches($text, '\]\((?!https?:|mailto:|#)([^)#\s]+)')) {
            if (-not (Test-Path -LiteralPath (Join-Path $document.DirectoryName $link.Groups[1].Value))) { "$($document.FullName): $($link.Groups[1].Value)" }
        }
    }
}

Export-ModuleMember -Function Get-RequirementPriority, Get-TraceabilityRow, Test-Traceability, Get-TestClassName, Get-PreReleaseDependency, Find-BrokenLink
