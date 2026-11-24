# ESLint and TypeScript type-check of the web workspaces.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Type-checking the web workspaces'
Invoke-Tool npm run typecheck --workspaces

Write-Step 'Linting the web workspaces'
Invoke-Tool npm run lint --workspaces
