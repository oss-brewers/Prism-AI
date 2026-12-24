#!/usr/bin/env pwsh
<#
.SYNOPSIS
    The deployment's smoke test (WP-8.12): drives a running stack of this folder, started with the offline model, through the example agent's
    approval and checks the console. It changes nothing but the one run it starts.

.DESCRIPTION
    Run it against a stack that ./deploy.ps1 up started with PRISM_ENVIRONMENT=Development and PRISM_OFFLINE_MODEL=true in .env (the offline model
    answers by rules: no key, no network). It mints its tokens with -Deploy's ./deploy.ps1 token, so the folder must use auth-local.yaml.

    Checks, one line each; the first that fails throws:
      a call without a token is refused (401); a run of the example agent `support` asked for a refund waits for approval; its pending request
      names refund_order and group:operators, and the tenant's queue lists it; a token of another tenant does not find the run (404); an operator
      approves it over the API; the run completes with the tool's result; the console answers 200 with its content security policy and the
      routes' prefix; /health/live and /health/ready answer 200.

.EXAMPLE
    ./deploy.ps1 init   # then, in .env: PRISM_ENVIRONMENT=Development, PRISM_OFFLINE_MODEL=true
    ./deploy.ps1 up
    ./smoke-test.ps1
#>
[CmdletBinding()]
param(
    # The deployment's folder, whose .env and deploy.ps1 the test reads; this script's own folder by default.
    [string] $Deploy = $PSScriptRoot,
    # The host's address; by default PRISM_AGENTS_BIND and PRISM_AGENTS_PORT of the folder's .env.
    [string] $Url,
    [int] $Seconds = 90
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$deployScript = Join-Path $Deploy 'deploy.ps1'
if (-not $Url) {
    $settings = @{}
    foreach ($line in Get-Content (Join-Path $Deploy '.env')) { if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$') { $settings[$Matches[1]] = $Matches[2].Trim() } }
    $bind = if ($settings['PRISM_AGENTS_BIND'] -and $settings['PRISM_AGENTS_BIND'] -notin '0.0.0.0', '::') { $settings['PRISM_AGENTS_BIND'] } else { '127.0.0.1' }
    $Url = "http://${bind}:$(if ($settings['PRISM_AGENTS_PORT']) { $settings['PRISM_AGENTS_PORT'] } else { '8090' })"
}

function Assert-That([bool] $Condition, [string] $What) {
    if (-not $Condition) { throw "FAILED: $What" }
    Write-Host "ok   $What" -ForegroundColor Green
}

function Get-Text($Response) { [Text.Encoding]::UTF8.GetString($Response.RawContentStream.ToArray()) }

function Wait-For([scriptblock] $Probe) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $value = & $Probe
        if ($value) { return $value }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

$api = "$Url/agents-api"
$operator = @{ Authorization = "Bearer $(& $deployScript token -Operator)" }
$stranger = @{ Authorization = "Bearer $(& $deployScript token -Tenant acme -Subject mallory -Permission runs.read)" }

Assert-That ((Invoke-WebRequest "$api/runs" -SkipHttpErrorCheck).StatusCode -eq 401) 'a call without a token is refused with 401'

$started = Invoke-RestMethod -Method Post "$api/agents/support/runs" -Headers $operator -ContentType 'application/json' -Body '{"input":"Please refund order 1234; it arrived broken."}'
$run = $started.run
Assert-That ([bool]$run) "POST /agents-api/agents/support/runs started run $run"

$waiting = Wait-For { $record = Invoke-RestMethod "$api/runs/$run" -Headers $operator; if ($record.status -notin 'created', 'running') { $record } }
Assert-That ($null -ne $waiting -and $waiting.status -eq 'waitingForApproval') "the run waits for approval (status $(if ($waiting) { $waiting.status }))"

$pending = @((Invoke-RestMethod "$api/runs/$run/pending" -Headers $operator).items)
Assert-That ($pending.Count -eq 1 -and $pending[0].tool -eq 'refund_order' -and @($pending[0].approval.approvers.assignees) -contains 'group:operators') `
    'GET /runs/{run}/pending names the call of refund_order and its approvers, group:operators'

$queue = @((Invoke-RestMethod "$api/approvals" -Headers $operator).items | Where-Object { $_.run -eq $run })
Assert-That ($queue.Count -eq 1) 'GET /approvals lists the request in the tenant''s queue'

Assert-That ((Invoke-WebRequest "$api/runs/$run" -Headers $stranger -SkipHttpErrorCheck).StatusCode -eq 404) 'a token of another tenant does not find the run (404)'

$request = [uri]::EscapeDataString($pending[0].requestId)
$decision = Invoke-WebRequest -Method Post "$api/runs/$run/approvals/$request" -Headers $operator -ContentType 'application/json' `
    -Body '{"decision":"approve","reason":"Smoke test: the order arrived broken."}' -SkipHttpErrorCheck
Assert-That ($decision.StatusCode -in 200, 202, 204) "an operator approves the call over the API ($($decision.StatusCode))"

$result = Wait-For { $reply = Invoke-WebRequest "$api/runs/$run/result" -Headers $operator -SkipHttpErrorCheck; if ($reply.StatusCode -ne 409) { $reply } }
$body = if ($result) { Get-Text $result | ConvertFrom-Json } else { $null }
Assert-That ($null -ne $body -and $result.StatusCode -eq 200 -and $body.status -eq 'completed' -and "$($body.output)" -match 'refunded 25\.00 for order 1234') `
    "the run completes with the tool's result: $(if ($body) { $body.output })"

$console = Invoke-WebRequest "$Url/console/" -SkipHttpErrorCheck
Assert-That ($console.StatusCode -eq 200 -and "$($console.Headers['Content-Security-Policy'])" -match "default-src 'self'" -and (Get-Text $console) -match 'name="prism-agents-api" content="/agents-api"') `
    'GET /console/ answers 200 with its content security policy and the routes'' prefix'
Assert-That ((Invoke-WebRequest "$Url/health/live" -SkipHttpErrorCheck).StatusCode -eq 200) 'GET /health/live answers 200'
Assert-That ((Invoke-WebRequest "$Url/health/ready" -SkipHttpErrorCheck).StatusCode -eq 200) 'GET /health/ready answers 200'
Write-Host 'The deployment''s smoke test passed.' -ForegroundColor Green
