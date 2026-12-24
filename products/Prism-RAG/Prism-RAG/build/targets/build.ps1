# Builds the solution with warnings as errors, then the web client.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step "Building the solution ($($Context.Configuration))"
Invoke-Tool dotnet build $Context.Solution --no-restore -warnaserror --nologo --configuration $Context.Configuration

Invoke-Target -Name 'web-build' -Context $Context
