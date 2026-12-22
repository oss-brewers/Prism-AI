# Vitest with coverage for the web workspaces. Cobertura reports land under artifacts/test/web/<workspace>.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Running the web tests with coverage'
# The separator is quoted: a bare -- is PowerShell's own end-of-parameters token and never reaches npm, which would
# then keep --coverage for itself, and the tests would run without coverage.
Invoke-Tool npm run test --workspaces '--' --coverage
