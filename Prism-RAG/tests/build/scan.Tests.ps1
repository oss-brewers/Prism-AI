BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/Scan.psm1') -Force

    $script:Permitted = @('MIT', 'Apache-2.0', 'BSD-3-Clause', 'ISC')

    function ConvertTo-Table([string]$Json) { return $Json | ConvertFrom-Json -AsHashtable }
}

Describe 'NuGet vulnerabilities' {
    It 'fixture report with a high-severity package fails' {
        $report = ConvertTo-Table @'
{ "version": 1, "projects": [ { "path": "src/Hosts/PrismRag.Api/PrismRag.Api.csproj", "frameworks": [ { "framework": "net10.0",
    "topLevelPackages": [ { "id": "Some.Package", "requestedVersion": "1.0.0", "resolvedVersion": "1.0.0",
        "vulnerabilities": [ { "severity": "High", "advisoryurl": "https://example.test/advisory/1" } ] } ],
    "transitivePackages": [ { "id": "Other.Package", "resolvedVersion": "2.1.0",
        "vulnerabilities": [ { "severity": "Moderate", "advisoryurl": "https://example.test/advisory/2" } ] } ] } ] } ] }
'@

        $findings = @(Get-NuGetVulnerabilities -Report $report)
        $blocking = @(Select-BlockingFinding $findings)

        $findings.Count | Should -Be 2
        $blocking.Count | Should -Be 1
        $blocking[0].Package | Should -Be 'Some.Package'
        $blocking[0].Project | Should -Be 'PrismRag.Api'
        $blocking[0].Severity | Should -Be 'high'
    }

    It 'a report without vulnerabilities has no findings' {
        $report = ConvertTo-Table '{ "version": 1, "projects": [ { "path": "a.csproj" }, { "path": "b.csproj", "frameworks": [ { "framework": "net10.0", "topLevelPackages": [ { "id": "X", "resolvedVersion": "1.0.0" } ] } ] } ] }'

        @(Get-NuGetVulnerabilities -Report $report).Count | Should -Be 0
        @(Select-BlockingFinding @()).Count | Should -Be 0
    }

    It 'low and moderate findings are reported but do not block' {
        $report = ConvertTo-Table '{ "projects": [ { "path": "a.csproj", "frameworks": [ { "transitivePackages": [ { "id": "X", "resolvedVersion": "1.0.0", "vulnerabilities": [ { "severity": "Low" }, { "severity": "Moderate" } ] } ] } ] } ] }'

        $findings = @(Get-NuGetVulnerabilities -Report $report)

        $findings.Count | Should -Be 2
        @(Select-BlockingFinding $findings).Count | Should -Be 0
    }
}

Describe 'npm vulnerabilities' {
    It 'a critical finding blocks and carries its advisory' {
        $report = ConvertTo-Table @'
{ "vulnerabilities": {
    "bad-package": { "name": "bad-package", "severity": "critical", "range": "<2.0.0", "via": [ { "url": "https://example.test/advisory/9", "severity": "critical" } ] },
    "mild-package": { "name": "mild-package", "severity": "low", "range": "*", "via": [ "bad-package" ] } } }
'@

        $findings = @(Get-NpmVulnerabilities -Report $report)
        $blocking = @(Select-BlockingFinding $findings)

        $findings.Count | Should -Be 2
        $blocking.Count | Should -Be 1
        $blocking[0].Package | Should -Be 'bad-package'
        $blocking[0].Advisory | Should -Be 'https://example.test/advisory/9'
    }

    It 'a clean audit has no findings' {
        @(Get-NpmVulnerabilities -Report (ConvertTo-Table '{ "vulnerabilities": {} }')).Count | Should -Be 0
    }
}

Describe 'Licences' {
    It 'judges <Expression> as permitted: <Expected>' -ForEach @(
        @{ Expression = 'MIT'; Expected = $true }
        @{ Expression = 'mit'; Expected = $true }
        @{ Expression = 'GPL-3.0-only'; Expected = $false }
        @{ Expression = '(MIT OR GPL-3.0-only)'; Expected = $true }
        @{ Expression = '(GPL-2.0-only OR GPL-3.0-only)'; Expected = $false }
        @{ Expression = 'MIT AND ISC'; Expected = $true }
        @{ Expression = '(MIT AND GPL-3.0-only)'; Expected = $false }
        @{ Expression = 'Apache-2.0 WITH LLVM-exception'; Expected = $true }
        @{ Expression = ''; Expected = $false }
    ) {
        Test-LicenceExpression $Expression $script:Permitted | Should -Be $Expected
    }

    It 'reports shipped packages with a licence that is not permitted, and ignores development-only ones' {
        $lock = ConvertTo-Table @'
{ "packages": {
    "": { "name": "root" },
    "src/Web/prismrag-web": { "name": "prismrag-web" },
    "node_modules/prismrag-web": { "resolved": "src/Web/prismrag-web", "link": true },
    "node_modules/react": { "version": "19.3.1", "license": "MIT" },
    "node_modules/copyleft": { "version": "1.0.0", "license": "GPL-3.0-only" },
    "node_modules/unlabelled": { "version": "0.1.0" },
    "node_modules/axe-core": { "version": "4.14.1", "license": "MPL-2.0", "dev": true },
    "node_modules/a/node_modules/nested": { "version": "2.0.0", "license": "(MIT OR Apache-2.0)" } } }
'@

        $violations = @(Get-NpmLicenceViolation -Lock $lock -Permitted $script:Permitted)

        ($violations.Package | Sort-Object) | Should -Be @('copyleft', 'unlabelled')
        ($violations | Where-Object Package -eq 'unlabelled').Licence | Should -Be 'not declared'
    }
}

Describe 'Secrets' {
    It 'finds a <Rule>' -ForEach @(
        @{ Rule = 'private key'; Text = '-----BEGIN RSA PRIVATE KEY-----' } # secret-scan:ignore (test data)
        @{ Rule = 'AWS access key id'; Text = 'key = AKIAABCDEFGHIJKLMNOP' } # secret-scan:ignore (test data)
        @{ Rule = 'GitHub token'; Text = 'token: ghp_abcdefghijklmnopqrstuvwxyz0123456789' } # secret-scan:ignore (test data)
        @{ Rule = 'Slack token'; Text = 'xoxb-1234567890-abcdefghij' } # secret-scan:ignore (test data)
        @{ Rule = 'assigned secret'; Text = 'password = "correct-horse-battery"' } # secret-scan:ignore (test data)
    ) {
        $findings = @(Find-SecretInText -Path 'file.txt' -Text "first line`n$Text`nlast line")

        $findings.Count | Should -Be 1
        $findings[0].Rule | Should -Be $Rule
        $findings[0].Line | Should -Be 2
    }

    It 'ignores placeholders, short values and ordinary text' {
        $text = @'
password = "<your password>"
api_key: "${API_KEY}"
secret = "short"
The password is rotated every ninety days.
Authorization: Bearer prismrag_<prefix>_<secret>
'@
        @(Find-SecretInText -Path 'README.md' -Text $text).Count | Should -Be 0
    }

    It 'skips a line that carries the ignore marker' {
        @(Find-SecretInText -Path 'fixture.txt' -Text 'password = "correct-horse-battery" # secret-scan:ignore').Count | Should -Be 0
    }
}

Describe 'Gitleaks findings' {
    It 'reads the rule, file, commit and line of each finding, and nothing of its value' {
        $report = @'
[ { "RuleID": "generic-api-key", "File": "src/a.cs", "Commit": "0123456789abcdef0123", "StartLine": 12, "Secret": "REDACTED", "Match": "key = REDACTED" },
  { "RuleID": "aws-access-token", "File": "b.ps1", "Commit": "fedcba9876543210", "StartLine": 3, "Secret": "REDACTED" } ]
'@

        $findings = @(Get-GitleaksFinding -Report $report)

        $findings.Count | Should -Be 2
        $findings[0].Rule | Should -Be 'generic-api-key'
        $findings[0].File | Should -Be 'src/a.cs'
        $findings[0].Commit | Should -Be '0123456789'
        $findings[0].Line | Should -Be 12
        ($findings[0].PSObject.Properties.Name -join ',') | Should -Be 'Rule,File,Commit,Line'
    }

    It 'an empty report has no findings' {
        @(Get-GitleaksFinding -Report '[]').Count | Should -Be 0
        @(Get-GitleaksFinding -Report 'null').Count | Should -Be 0
        @(Get-GitleaksFinding -Report '').Count | Should -Be 0
    }
}
