# The logic of the scan target: reading vulnerability reports, checking licences and finding secrets.
# Kept apart from the script that runs the tools so that it can be tested with fixture data.

Set-StrictMode -Version Latest

$script:Blocking = @('high', 'critical')

function Get-Value($Table, [string]$Key, $Default = $null) {
    if ($Table -is [System.Collections.IDictionary] -and $Table.Contains($Key) -and $null -ne $Table[$Key]) { return $Table[$Key] }
    return $Default
}

<# Findings from "dotnet list package --vulnerable --include-transitive --format json", one per package and advisory. #>
function Get-NuGetVulnerabilities {
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Report)

    $findings = [System.Collections.Generic.List[object]]::new()
    foreach ($project in @(Get-Value $Report 'projects' @())) {
        $name = [System.IO.Path]::GetFileNameWithoutExtension([string](Get-Value $project 'path' ''))
        foreach ($framework in @(Get-Value $project 'frameworks' @())) {
            $packages = @(Get-Value $framework 'topLevelPackages' @()) + @(Get-Value $framework 'transitivePackages' @())
            foreach ($package in $packages) {
                foreach ($vulnerability in @(Get-Value $package 'vulnerabilities' @())) {
                    $findings.Add([pscustomobject]@{
                            Source   = 'NuGet'
                            Project  = $name
                            Package  = [string](Get-Value $package 'id' '')
                            Version  = [string](Get-Value $package 'resolvedVersion' '')
                            Severity = ([string](Get-Value $vulnerability 'severity' 'unknown')).ToLowerInvariant()
                            Advisory = [string](Get-Value $vulnerability 'advisoryurl' '')
                        })
                }
            }
        }
    }
    return $findings.ToArray()
}

<# Findings from "npm audit --json", one per vulnerable package. #>
function Get-NpmVulnerabilities {
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Report)

    $findings = [System.Collections.Generic.List[object]]::new()
    $vulnerabilities = Get-Value $Report 'vulnerabilities' @{}
    foreach ($name in $vulnerabilities.Keys) {
        $entry = $vulnerabilities[$name]
        $advisory = @(Get-Value $entry 'via' @()) | Where-Object { $_ -is [System.Collections.IDictionary] } | Select-Object -First 1
        $findings.Add([pscustomobject]@{
                Source   = 'npm'
                Project  = ''
                Package  = $name
                Version  = [string](Get-Value $entry 'range' '')
                Severity = ([string](Get-Value $entry 'severity' 'unknown')).ToLowerInvariant()
                Advisory = if ($advisory) { [string](Get-Value $advisory 'url' '') } else { '' }
            })
    }
    return $findings.ToArray()
}

<# The findings that fail the scan: high and critical. Lower severities are reported but do not block. #>
function Select-BlockingFinding {
    param([AllowEmptyCollection()][object[]]$Findings = @())
    return @($Findings | Where-Object { $script:Blocking -contains $_.Severity })
}

<#
    True when an SPDX licence expression is satisfied by the permitted list: every part of an AND must be
    permitted, one part of an OR is enough. "WITH <exception>" is judged by the licence before it.
#>
function Test-LicenceExpression {
    param([AllowEmptyString()][string]$Expression, [Parameter(Mandatory)][string[]]$Permitted)

    $text = $Expression.Trim()
    if (-not $text) { return $false }
    while ($text.StartsWith('(') -and $text.EndsWith(')')) { $text = $text.Substring(1, $text.Length - 2).Trim() }

    if ($text -match '\sOR\s') {
        foreach ($part in ($text -split '\s+OR\s+')) { if (Test-LicenceExpression $part $Permitted) { return $true } }
        return $false
    }
    if ($text -match '\sAND\s') {
        foreach ($part in ($text -split '\s+AND\s+')) { if (-not (Test-LicenceExpression $part $Permitted)) { return $false } }
        return $true
    }

    $licence = ($text -split '\s+WITH\s+')[0].Trim()
    return @($Permitted | Where-Object { $_ -ieq $licence }).Count -gt 0
}

<# npm packages that ship with the product (not development-only) whose licence is not on the permitted list. #>
function Get-NpmLicenceViolation {
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Lock, [Parameter(Mandatory)][string[]]$Permitted)

    $violations = [System.Collections.Generic.List[object]]::new()
    $packages = Get-Value $Lock 'packages' @{}
    foreach ($path in $packages.Keys) {
        $marker = 'node_modules/'
        $index = $path.LastIndexOf($marker)
        if ($index -lt 0) { continue }
        $entry = $packages[$path]
        if ((Get-Value $entry 'link' $false) -or (Get-Value $entry 'dev' $false)) { continue }

        $licence = [string](Get-Value $entry 'license' '')
        if (-not (Test-LicenceExpression $licence $Permitted)) {
            $violations.Add([pscustomobject]@{
                    Package = $path.Substring($index + $marker.Length)
                    Version = [string](Get-Value $entry 'version' '')
                    Licence = if ($licence) { $licence } else { 'not declared' }
                })
        }
    }
    return $violations.ToArray()
}

$script:SecretRules = [ordered]@{
    'private key'       = '-----BEGIN (?:RSA |EC |DSA |OPENSSH |PGP )?PRIVATE KEY-----'
    'AWS access key id' = '\bAKIA[0-9A-Z]{16}\b'
    'GitHub token'      = '\bgh[pousr]_[A-Za-z0-9]{36,}\b'
    'Slack token'       = '\bxox[baprs]-[A-Za-z0-9-]{10,}\b'
    'assigned secret'   = '(?i)\b(?:password|passwd|secret|api[_-]?key|access[_-]?token)\b\s*[:=]\s*["''][^"''\s<>${}]{12,}["'']'
}

<#
    Lines of a text that look like a committed secret. A line that carries the marker "secret-scan:ignore"
    is skipped, for test fixtures and documentation that must show the shape of a secret.
#>
function Find-SecretInText {
    param([Parameter(Mandatory)][string]$Path, [AllowEmptyString()][string]$Text)

    $findings = [System.Collections.Generic.List[object]]::new()
    $number = 0
    foreach ($line in ($Text -split "`r?`n")) {
        $number++
        if ($line -match 'secret-scan:ignore') { continue }
        foreach ($rule in $script:SecretRules.Keys) {
            if ($line -cmatch $script:SecretRules[$rule]) {
                $findings.Add([pscustomobject]@{ Path = $Path; Line = $number; Rule = $rule })
                break
            }
        }
    }
    return $findings.ToArray()
}

<#
    The findings of a Gitleaks JSON report (the history scan, WP-9.10): each one's rule, file, short commit and line, and
    never its value, which the redacted report holds as REDACTED anyway. An empty report or "null" has none.
#>
function Get-GitleaksFinding {
    param([AllowEmptyString()][string]$Report)

    if ([string]::IsNullOrWhiteSpace($Report)) { return @() }
    $parsed = $Report | ConvertFrom-Json -AsHashtable
    if ($null -eq $parsed) { return @() }
    return @($parsed | ForEach-Object {
            [pscustomobject]@{
                Rule   = [string](Get-Value $_ 'RuleID' '')
                File   = [string](Get-Value $_ 'File' '')
                Commit = ([string](Get-Value $_ 'Commit' '')).Substring(0, [Math]::Min(10, ([string](Get-Value $_ 'Commit' '')).Length))
                Line   = [int](Get-Value $_ 'StartLine' 0)
            }
        })
}

Export-ModuleMember -Function Get-NuGetVulnerabilities, Get-NpmVulnerabilities, Select-BlockingFinding, Test-LicenceExpression,
    Get-NpmLicenceViolation, Find-SecretInText, Get-GitleaksFinding
