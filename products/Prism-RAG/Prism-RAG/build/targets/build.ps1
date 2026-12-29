# Builds the solution with warnings as errors.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step "Building the solution ($($Context.Configuration))"
Invoke-Tool dotnet build $Context.Solution --no-restore -warnaserror --nologo --configuration $Context.Configuration
