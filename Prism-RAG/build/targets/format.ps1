# Verifies formatting of C# and web sources. -Fix applies it instead.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

# Prism Workflow is referenced from source, from a clone beside the repository (WP-6.18). Its formatting is its own
# repository's concern, and here it would depend on whatever .editorconfig sits above the clone, so it is left out.
$excludeSibling = '--exclude', '../../Prism-Workflow'

if ($Context.Fix) {
    Write-Step 'Formatting C# sources'
    Invoke-Tool dotnet format $Context.Solution --no-restore @excludeSibling

    Write-Step 'Formatting web sources'
    Invoke-Tool npm run format
}
else {
    Write-Step 'Checking C# formatting'
    Invoke-Tool dotnet format $Context.Solution --no-restore --verify-no-changes @excludeSibling

    Write-Step 'Checking web formatting'
    Invoke-Tool npm run format:check
}
