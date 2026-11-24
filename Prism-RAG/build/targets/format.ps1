# Verifies formatting of C# and web sources. -Fix applies it instead.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

if ($Context.Fix) {
    Write-Step 'Formatting C# sources'
    Invoke-Tool dotnet format $Context.Solution --no-restore

    Write-Step 'Formatting web sources'
    Invoke-Tool npm run format
}
else {
    Write-Step 'Checking C# formatting'
    Invoke-Tool dotnet format $Context.Solution --no-restore --verify-no-changes

    Write-Step 'Checking web formatting'
    Invoke-Tool npm run format:check
}
