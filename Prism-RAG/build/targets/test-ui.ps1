# Browser journeys (Category=UI): the production build of the web client, served by the API host on a port of this
# machine with PostgreSQL in a container, driven by Playwright in Chromium with an accessibility audit on each page.
# Builds the web client and installs the browser first; on Linux the browser's system libraries too.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Invoke-Target -Name 'web-build' -Context $Context

$project = Join-Path $Context.SolutionRoot 'tests/PrismRag.UI.E2E/PrismRag.UI.E2E.csproj'
Write-Step 'Building the browser journeys'
Invoke-Tool dotnet build $project --configuration $Context.Configuration

Write-Step 'Installing the browser'
$installer = Join-Path $Context.SolutionRoot "tests/PrismRag.UI.E2E/bin/$($Context.Configuration)/net10.0/playwright.ps1"
$arguments = @('install', 'chromium')
if ($IsLinux) { $arguments += '--with-deps' }
Invoke-Tool pwsh -NoProfile -File $installer @arguments

# The tier is this one project, so its earlier reports are removed here: a run of one project keeps them, and those of an
# earlier build would be merged into the coverage against line numbers that no longer match.
Clear-TestResults (Join-Path $Context.ArtifactsRoot 'test/ui')
$ui = $Context.Clone()
$ui.Project = 'PrismRag.UI.E2E'
Invoke-TestTier -Context $ui -Tier 'UI'
