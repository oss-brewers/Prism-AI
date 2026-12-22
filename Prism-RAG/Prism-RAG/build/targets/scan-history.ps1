# The secret scan of the whole git history (WP-9.10), with Gitleaks (MIT) in its pinned image. It reads a bare mirror
# of the committed history only, so that no working file, tracked or not, is ever read. No value is printed: the report
# is redacted, and a finding is shown by its rule, file, commit and line. A finding build/gitleaks-ignore.txt lists by
# fingerprint was reviewed and is not a secret; any other fails the scan.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Tools.psm1') -Force
Import-Module (Join-Path $PSScriptRoot '../lib/Scan.psm1') -Force

$image = Get-PinnedImage -Name gitleaks -Pins (Get-ToolPins -SolutionRoot $Context.SolutionRoot)
$repositoryRoot = (& git -C $Context.SolutionRoot rev-parse --show-toplevel)
$work = Join-Path $Context.SolutionRoot 'artifacts/scan-history'
if ([System.IO.Directory]::Exists($work)) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $work | Out-Null

Write-Step 'Mirroring the committed history'
Invoke-Tool git clone --quiet --mirror $repositoryRoot (Join-Path $work 'repo.git')
[System.IO.File]::Copy((Join-Path $Context.SolutionRoot 'build/gitleaks-ignore.txt'), (Join-Path $work 'ignore.txt'))

Write-Step "Scanning every commit with $image"
Invoke-Tool docker run --rm -v "${work}:/scan" $image git /scan/repo.git '--log-opts=--all' '--redact=100' --no-banner `
    --report-format json --report-path /scan/report.json --gitleaks-ignore-path /scan/ignore.txt --exit-code 0

$findings = @(Get-GitleaksFinding -Report ([System.IO.File]::ReadAllText((Join-Path $work 'report.json'))))
Write-Host "History: $($findings.Count) finding(s) not on the reviewed list."
foreach ($finding in $findings) { Write-Host "  [$($finding.Rule)] $($finding.File):$($finding.Line) in $($finding.Commit)" }
Remove-Item -LiteralPath (Join-Path $work 'repo.git') -Recurse -Force
if ($findings.Count -gt 0) { exit 1 }
exit 0
