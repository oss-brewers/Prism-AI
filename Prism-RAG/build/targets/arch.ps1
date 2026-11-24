# Runs the architecture tests (dependency and convention rules) and the framework probe (the Agent Framework
# surface the design depends on). Both are also part of test-unit; this target runs just the two, quickly.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

foreach ($project in @('PrismRag.ArchitectureTests', 'PrismRag.FrameworkProbe')) {
    Write-Step "Running $project"
    Invoke-Tool dotnet test --project (Resolve-TestProject $Context $project) --configuration $Context.Configuration
}
