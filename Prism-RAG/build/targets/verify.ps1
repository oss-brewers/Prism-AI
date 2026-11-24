# The checks that guard the whole solution: formatting, lint, build, tracker, dependencies and contracts.
# A step whose target does not exist yet is skipped with a notice that names the work package delivering it,
# so that this target grows stricter as the plan is executed without ever passing by accident.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$steps = @(
    @{ Name = 'format'; Context = (Copy-Context $Context @{ Fix = $false }) },
    @{ Name = 'web-lint'; Context = $Context },
    @{ Name = 'build'; Context = $Context },
    @{ Name = 'status'; Context = (Copy-Context $Context @{ Check = $true }) },
    @{ Name = 'deps-check'; Context = $Context },
    @{ Name = 'arch'; Context = $Context },
    @{ Name = 'api-check'; Context = $Context },
    @{ Name = 'openapi-check'; Context = $Context },
    @{ Name = 'web-client-check'; Context = $Context }
)

$skipped = @()
foreach ($step in $steps) {
    if (Test-TargetAvailable $step.Name) {
        Invoke-Target -Name $step.Name -Context $step.Context
    }
    else {
        $skipped += "$($step.Name) (arrives with $($Context.Targets[$step.Name].From))"
    }
}

if ($skipped.Count -gt 0) {
    Write-Step 'Steps not run because their targets do not exist yet'
    foreach ($item in $skipped) { Write-Host "  - $item" -ForegroundColor Yellow }
}
