# Runs the architecture tests: the dependency and convention rules, the target rules, and what the carve-out removed
# staying removed (RAG-PLT-1, RAG-PLT-2). They are also part of test-unit; this target runs just them, quickly.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

foreach ($project in @('PrismRag.ArchitectureTests')) {
    Write-Step "Running $project"
    Invoke-Tool dotnet test --project (Resolve-TestProject $Context $project) --configuration $Context.Configuration
}
