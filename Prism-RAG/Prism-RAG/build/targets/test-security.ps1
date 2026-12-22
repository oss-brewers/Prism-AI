# Security suites: isolation, the authorization matrix, SSRF, XSS, sandbox and injection fixtures.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Security'
