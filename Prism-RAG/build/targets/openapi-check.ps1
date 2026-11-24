# Compares the API description the build produces with the committed openapi/v1.json and fails on a
# breaking change: a removed path or operation, a removed response property, a new required request
# property, a changed type or a narrowed enum. Additive changes are listed and pass.
#
# The committed description and the step that generates the current one from PrismRag.Api arrive with
# WP-1.11. Until both exist there is nothing to compare, and the target says so and passes.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/OpenApiDiff.psm1') -Force

Write-Step 'Checking the API description for breaking changes'

$baselinePath = Join-Path $Context.SolutionRoot 'openapi/v1.json'
$currentPath = Join-Path $Context.ArtifactsRoot 'openapi/v1.json'

if (-not (Test-Path -LiteralPath $baselinePath)) {
    Write-Host 'openapi/v1.json does not exist yet (it arrives with WP-1.11), so there is no API description to compare.'
    exit 0
}
if (-not (Test-Path -LiteralPath $currentPath)) {
    throw "The committed description exists but the build produced none at artifacts/openapi/v1.json. The generation step belongs to WP-1.11."
}

$baseline = Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json -AsHashtable
$current = Get-Content -LiteralPath $currentPath -Raw | ConvertFrom-Json -AsHashtable
$changes = @(Compare-OpenApiDocument -Baseline $baseline -Current $current)

foreach ($change in $changes) {
    $label = if ($change.Breaking) { 'BREAKING' } else { 'additive' }
    Write-Host ("  [{0}] {1}: {2} ({3})" -f $label, $change.Kind, $change.Where, $change.Detail)
}

$breaking = @($changes | Where-Object Breaking)
if ($breaking.Count -gt 0) {
    Write-Host ''
    Write-Host "$($breaking.Count) breaking change(s). A breaking change needs a new API version, not a change to v1."
    exit 1
}

if ($changes.Count -gt 0) {
    Write-Host ''
    Write-Host "$($changes.Count) additive change(s). Commit the new description to openapi/v1.json."
}
else {
    Write-Host 'The API description is unchanged.'
}
exit 0
