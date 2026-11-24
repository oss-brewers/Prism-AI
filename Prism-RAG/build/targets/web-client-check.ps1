# Fails when the generated API types differ from openapi/v1.json.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Checking the generated API types against openapi/v1.json'
Invoke-Tool npm run check --workspace '@prismrag/client'
