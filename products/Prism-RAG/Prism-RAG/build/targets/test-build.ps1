# Runs the tests of these build scripts (tests/build/*.Tests.ps1) with Pester.
#
# Pester is kept under artifacts/tools so that nothing is installed on the machine: the pinned version is
# downloaded there once and imported from there.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$pesterVersion = '5.7.1'
$modules = Join-Path $Context.ArtifactsRoot 'tools/psmodules'
$manifest = Join-Path $modules "Pester/$pesterVersion/Pester.psd1"

if (-not (Test-Path -LiteralPath $manifest)) {
    Write-Step "Downloading Pester $pesterVersion into artifacts/tools"
    New-Item -ItemType Directory -Force -Path $modules | Out-Null
    Save-Module -Name Pester -RequiredVersion $pesterVersion -Path $modules -Repository PSGallery -Force
}

Write-Step 'Running the build-script tests'
Get-Module Pester | Remove-Module -Force
Import-Module $manifest -Force

$configuration = New-PesterConfiguration
$configuration.Run.Path = Join-Path $Context.SolutionRoot 'tests/build'
$configuration.Run.PassThru = $true
$configuration.Output.Verbosity = 'Normal'
$configuration.TestResult.Enabled = $true
$configuration.TestResult.OutputFormat = 'NUnitXml'
$configuration.TestResult.OutputPath = Join-Path $Context.ArtifactsRoot 'test/build/results.xml'

$result = Invoke-Pester -Configuration $configuration
if ($result.FailedCount -gt 0 -or $result.Result -ne 'Passed') {
    Write-Host "Build-script tests: $($result.FailedCount) failed of $($result.TotalCount)."
    exit 1
}

Write-Host "Build-script tests: $($result.PassedCount) passed."
exit 0
