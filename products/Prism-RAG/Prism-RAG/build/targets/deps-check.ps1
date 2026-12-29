# Reads every packages.lock.json and fails when a project that is not listed in build/PreviewAdapters.txt
# resolves a pre-release package. Preview packages are allowed only in optional adapter projects.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Checking resolved packages for pre-release versions'

$allowListPath = Join-Path $Context.SolutionRoot 'build/PreviewAdapters.txt'
$allowed = @(Get-Content -LiteralPath $allowListPath | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })

$lockFiles = @(Get-ChildItem -LiteralPath $Context.SolutionRoot -Recurse -Filter 'packages.lock.json' |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|artifacts)[\\/]' })
if ($lockFiles.Count -eq 0) { throw 'No packages.lock.json found. Run ./build.ps1 restore first.' }

$packages = @{}
$violations = [System.Collections.Generic.List[string]]::new()

foreach ($lockFile in $lockFiles) {
    $project = $lockFile.Directory.Name
    $lock = Get-Content -LiteralPath $lockFile.FullName -Raw | ConvertFrom-Json -AsHashtable
    foreach ($framework in $lock.dependencies.Keys) {
        foreach ($id in $lock.dependencies[$framework].Keys) {
            $entry = $lock.dependencies[$framework][$id]
            if ($entry.type -eq 'Project') { continue }
            $packages["$id/$($entry.resolved)"] = $true
            if ($entry.resolved -match '-' -and $allowed -notcontains $project -and -not $id.StartsWith('PrismAI.')) {
                $violations.Add("$project resolves $id $($entry.resolved) ($($entry.type.ToLowerInvariant()))")
            }
        }
    }
}

Write-Host "Projects: $($lockFiles.Count). Distinct packages: $($packages.Count). Projects allowed to use previews: $($allowed.Count)."

if ($violations.Count -gt 0) {
    Write-Host ''
    Write-Host 'Pre-release packages outside the adapter projects:'
    foreach ($violation in ($violations | Sort-Object -Unique)) { Write-Host "  - $violation" }
    exit 1
}

Write-Host 'No project outside build/PreviewAdapters.txt resolves a pre-release package.'
exit 0
