# Vitest with coverage for the web workspaces. Cobertura reports land under artifacts/test/web/<workspace>.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Running the web tests with coverage'
Invoke-Tool npm run test --workspaces -- --coverage
