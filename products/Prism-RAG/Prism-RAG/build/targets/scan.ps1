# Vulnerable-package, licence and secret scans. Fails on a high or critical vulnerability, on a shipped npm
# package whose licence is not permitted, and on anything that looks like a committed secret.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Scan.psm1') -Force

$problems = [System.Collections.Generic.List[string]]::new()

function Show-Findings([object[]]$Findings) {
    foreach ($finding in $Findings) {
        Write-Host ("  [{0}] {1} {2} {3} {4}" -f $finding.Severity, $finding.Source, $finding.Package, $finding.Version, $finding.Advisory)
    }
}

# --- NuGet -------------------------------------------------------------------

Write-Step 'Checking NuGet packages for known vulnerabilities'
$json = (& dotnet list $Context.Solution package --vulnerable --include-transitive --format json 2>&1) -join "`n"
if ($LASTEXITCODE -ne 0) { throw "dotnet list package failed: $json" }
$nuget = @(Get-NuGetVulnerabilities -Report ($json | ConvertFrom-Json -AsHashtable))
Write-Host "NuGet: $($nuget.Count) finding(s)."
Show-Findings $nuget
if (@(Select-BlockingFinding $nuget).Count -gt 0) { $problems.Add('NuGet packages with a high or critical vulnerability') }

# --- npm ---------------------------------------------------------------------

Write-Step 'Checking shipped npm packages for known vulnerabilities'
$npm = Get-Command -Name npm -CommandType Application | Select-Object -First 1
Push-Location -LiteralPath $Context.SolutionRoot
try { $json = (& $npm.Source audit --omit=dev --json 2>$null) -join "`n" }
finally { Pop-Location }
# npm audit exits with 1 when it finds anything; the findings decide, not the exit code.
$global:LASTEXITCODE = 0
$audit = $json | ConvertFrom-Json -AsHashtable
if ($audit.ContainsKey('error')) { throw "npm audit failed: $($audit['error'] | ConvertTo-Json -Compress)" }
$npmFindings = @(Get-NpmVulnerabilities -Report $audit)
Write-Host "npm: $($npmFindings.Count) finding(s)."
Show-Findings $npmFindings
if (@(Select-BlockingFinding $npmFindings).Count -gt 0) { $problems.Add('npm packages with a high or critical vulnerability') }

# --- licences ----------------------------------------------------------------

Write-Step 'Checking the licences of shipped npm packages'
$permitted = @(Get-Content -LiteralPath (Join-Path $Context.SolutionRoot 'build/permitted-licences.txt') |
        ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
$lock = Get-Content -LiteralPath (Join-Path $Context.SolutionRoot 'package-lock.json') -Raw | ConvertFrom-Json -AsHashtable
$violations = @(Get-NpmLicenceViolation -Lock $lock -Permitted $permitted)
Write-Host "Licences: $($violations.Count) shipped package(s) outside the permitted list."
foreach ($violation in $violations) { Write-Host "  $($violation.Package) $($violation.Version): $($violation.Licence)" }
if ($violations.Count -gt 0) { $problems.Add('shipped npm packages with a licence that is not permitted') }

# --- secrets -----------------------------------------------------------------

# The files of this product only (products/Prism-RAG, the folder above the solution): the repository holds the suite's
# other products too, whose fixtures are theirs to scan (C7.3). The paths are the repository's, as git prints them.
Write-Step 'Scanning tracked files for secrets'
$repositoryRoot = (& git -C $Context.SolutionRoot rev-parse --show-toplevel)
$productRoot = [System.IO.Path]::GetFullPath((Join-Path $Context.SolutionRoot '..'))
$files = @(& git -C $productRoot ls-files --full-name -- .) | Where-Object {
    $_ -notmatch '(^|/)(package-lock\.json|packages\.lock\.json|THIRD-PARTY-NOTICES\.md)$' -and
    $_ -notmatch '\.(png|jpg|jpeg|gif|ico|webp|pdf|zip|gz|onnx|woff2?|docx|xlsx|pptx|snk)$'
}
$secrets = [System.Collections.Generic.List[object]]::new()
foreach ($file in $files) {
    $path = Join-Path $repositoryRoot $file
    # Read through .NET: a file whose name starts with a dot is hidden on Linux, and the item cmdlets skip those.
    if (-not [System.IO.File]::Exists($path) -or [System.IO.FileInfo]::new($path).Length -gt 1MB) { continue }
    foreach ($finding in @(Find-SecretInText -Path $file -Text ([System.IO.File]::ReadAllText($path)))) { $secrets.Add($finding) }
}
Write-Host "Secrets: $($secrets.Count) suspicious line(s) in $(@($files).Count) tracked file(s)."
foreach ($secret in $secrets) { Write-Host "  $($secret.Path):$($secret.Line) looks like a $($secret.Rule)" }
if ($secrets.Count -gt 0) { $problems.Add('lines that look like committed secrets') }

# --- result ------------------------------------------------------------------

if ($problems.Count -gt 0) {
    Write-Host ''
    Write-Host 'The scan failed:'
    foreach ($problem in $problems) { Write-Host "  - $problem" }
    exit 1
}

Write-Host ''
Write-Host 'The scan found nothing that blocks.'
exit 0
