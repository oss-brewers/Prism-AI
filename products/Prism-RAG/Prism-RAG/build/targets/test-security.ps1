# Security suites: isolation, access on every route and tool, SSRF, uploads, injection and redaction fixtures.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-TestTier -Context $Context -Tier 'Security'
