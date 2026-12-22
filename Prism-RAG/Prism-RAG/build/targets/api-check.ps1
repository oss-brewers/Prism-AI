# Verifies the public-API baselines. A project whose public surface is a contract keeps the list of its
# public members in PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt, and the analyzer fails the build when
# the code and the lists disagree. This target makes sure every such project has both files and none of
# them hides a removal, then builds those projects with the analyzer's rules as errors.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Checking the public-API baselines'

$projects = @(Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'src') -Recurse -Filter '*.csproj' | Where-Object {
        $name = $_.BaseName
        $name -in @('PrismRag.SharedKernel', 'PrismRag.Abstractions', 'PrismRag.Abstractions.Agents', 'PrismRag.Plugins.Sdk', 'PrismRag.Client') -or $name.EndsWith('.Contracts')
    })

$problems = [System.Collections.Generic.List[string]]::new()
foreach ($project in $projects) {
    foreach ($file in @('PublicAPI.Shipped.txt', 'PublicAPI.Unshipped.txt')) {
        $path = Join-Path $project.Directory.FullName $file
        if (-not (Test-Path -LiteralPath $path)) {
            $problems.Add("$($project.BaseName) has no $file.")
            continue
        }
        $removed = @(Get-Content -LiteralPath $path | Where-Object { $_.StartsWith('*REMOVED*') })
        if ($removed.Count -gt 0) {
            $problems.Add("$($project.BaseName)/$file lists $($removed.Count) removed member(s). Removing a public member is a breaking change and needs a new contract version.")
        }
    }
}

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) { Write-Host "  - $problem" }
    exit 1
}

foreach ($project in $projects) {
    Invoke-Tool dotnet build $project.FullName --no-restore --nologo -v q -warnaserror --configuration $Context.Configuration
}

Write-Host "Public-API baselines are consistent for $($projects.Count) project(s)."
exit 0
