# ESLint and TypeScript type-check of the TypeScript client, the one workspace.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Type-checking the TypeScript client'
Invoke-Tool npm run typecheck --workspaces

Write-Step 'Linting the TypeScript client'
Invoke-Tool npm run lint --workspaces
