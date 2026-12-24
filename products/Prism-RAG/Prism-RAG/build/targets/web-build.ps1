# Production build of the web client. The build fails when the initial scripts exceed the bundle-size budget.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Building the web client'
Invoke-Tool npm run build --workspace prismrag-web
