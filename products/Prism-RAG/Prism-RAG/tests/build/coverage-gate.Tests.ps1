BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/Coverage.psm1') -Force

    $script:Root = 'C:/repo/Prism-RAG'

    $script:Thresholds = @{
        default      = @{ line = 85; branch = 75 }
        changedLines = @{ line = 90 }
        groups       = [ordered]@{
            core    = @{ line = 95; branch = 90; assemblies = @('PrismRag.SharedKernel'); excludeNamespaces = @('*.Infrastructure.Migrations*', '*.Endpoints') }
            plugins = @{ line = 80; branch = 70; assemblies = @('PrismRag.Plugins.*') }
            web     = @{ line = 80; branch = 70; paths = @('src/Web/prismrag-web/src/**'); excludeFiles = @('**/src/test/**', '**/*.d.ts', '**/*.test.tsx') }
        }
        exclude      = @{ assemblies = @('*.Tests'); files = @('**/*.g.cs', '**/Program.cs') }
    }

    # Builds a Cobertura document. Each class is: package, class name, file, and lines as "number:hits" or "number:hits:covered/total".
    function New-Report([object[]]$Classes) {
        $xml = [System.Text.StringBuilder]::new('<coverage><packages>')
        foreach ($group in ($Classes | Group-Object { $_[0] })) {
            [void]$xml.Append("<package name=`"$($group.Name)`"><classes>")
            foreach ($class in $group.Group) {
                $name = [System.Security.SecurityElement]::Escape($class[1])
                [void]$xml.Append("<class name=`"$name`" filename=`"$script:Root/$($class[2])`"><lines>")
                foreach ($line in $class[3]) {
                    $parts = $line -split ':'
                    $condition = if ($parts.Count -gt 2) { " condition-coverage=`"50% ($($parts[2]))`"" } else { '' }
                    [void]$xml.Append("<line number=`"$($parts[0])`" hits=`"$($parts[1])`"$condition />")
                }
                [void]$xml.Append('</lines></class>')
            }
            [void]$xml.Append('</classes></package>')
        }
        [void]$xml.Append('</packages></coverage>')
        return @(ConvertFrom-CoberturaDocument -Document ([xml]$xml.ToString()) -SolutionRoot $script:Root)
    }

    function Get-Row($Rows, [string]$Unit) { return $Rows | Where-Object Unit -eq $Unit }
}

Describe 'Measure-Coverage' {
    It 'passes when all assemblies meet thresholds' {
        $lines = New-Report @(
            @('PrismRag.SharedKernel', 'PrismRag.SharedKernel.Result', 'src/BuildingBlocks/PrismRag.SharedKernel/Result.cs', @('1:1', '2:1:2/2')),
            @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('1:1', '2:1', '3:1', '4:1', '5:1', '6:1', '7:0')))

        $rows = Measure-Coverage -Lines $lines -Thresholds $script:Thresholds

        $rows.Count | Should -Be 2
        ($rows | Where-Object { -not $_.Passed }) | Should -BeNullOrEmpty
    }

    It 'fails when one assembly is below line threshold' {
        $lines = New-Report @(, @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('1:1', '2:0', '3:0', '4:1')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'PrismRag.Api'

        $row.LinePercent | Should -Be 50
        $row.Passed | Should -BeFalse
    }

    It 'fails when below branch threshold' {
        $lines = New-Report @(, @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('1:1:1/2', '2:1:1/2')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'PrismRag.Api'

        $row.LinePercent | Should -Be 100
        $row.BranchPercent | Should -Be 50
        $row.Passed | Should -BeFalse
    }

    It 'core group overrides default' {
        # 90 % passes the default of 85 % but not the core threshold of 95 %.
        $hits = @('1:1', '2:1', '3:1', '4:1', '5:1', '6:1', '7:1', '8:1', '9:1', '10:0')
        $lines = New-Report @(
            @('PrismRag.SharedKernel', 'PrismRag.SharedKernel.Result', 'src/BuildingBlocks/PrismRag.SharedKernel/Result.cs', $hits),
            @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', $hits))

        $rows = Measure-Coverage -Lines $lines -Thresholds $script:Thresholds

        (Get-Row $rows 'PrismRag.SharedKernel').Group | Should -Be 'core'
        (Get-Row $rows 'PrismRag.SharedKernel').Passed | Should -BeFalse
        (Get-Row $rows 'PrismRag.Api').Group | Should -Be 'default'
        (Get-Row $rows 'PrismRag.Api').Passed | Should -BeTrue
    }

    It 'matches a wildcard group when no exact name matches' {
        $lines = New-Report @(, @('PrismRag.Plugins.Search.Postgres', 'PrismRag.Plugins.Search.Postgres.Index', 'src/Plugins/Search/Index.cs', @('1:1', '2:1', '3:1', '4:1', '5:0')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'PrismRag.Plugins.Search.Postgres'

        $row.Group | Should -Be 'plugins'
        $row.LineThreshold | Should -Be 80
        $row.Passed | Should -BeTrue
    }

    It 'excluded namespace is ignored' {
        $lines = New-Report @(
            @('PrismRag.SharedKernel', 'PrismRag.SharedKernel.Result', 'src/BuildingBlocks/PrismRag.SharedKernel/Result.cs', @('1:1')),
            @('PrismRag.SharedKernel', 'PrismRag.SharedKernel.Endpoints.Routes', 'src/BuildingBlocks/PrismRag.SharedKernel/Endpoints/Routes.cs', @('1:0', '2:0')),
            @('PrismRag.SharedKernel', 'PrismRag.SharedKernel.Infrastructure.Migrations.Initial', 'src/BuildingBlocks/PrismRag.SharedKernel/Infrastructure/Initial.cs', @('1:0')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'PrismRag.SharedKernel'

        $row.Lines | Should -Be 1
        $row.Passed | Should -BeTrue
    }

    It 'excluded files and assemblies are ignored' {
        $lines = New-Report @(
            @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('1:1')),
            @('PrismRag.Api', 'Program', 'src/Hosts/PrismRag.Api/Program.cs', @('1:0', '2:0')),
            @('PrismRag.Api', 'PrismRag.Api.Generated', 'src/Hosts/PrismRag.Api/Routes.g.cs', @('1:0')),
            @('PrismRag.Api.Tests', 'PrismRag.Api.Tests.HealthTests', 'tests/PrismRag.Api.Tests/HealthTests.cs', @('1:0')))

        $rows = Measure-Coverage -Lines $lines -Thresholds $script:Thresholds

        $rows.Count | Should -Be 1
        $rows[0].Lines | Should -Be 1
    }

    It 'unknown assembly uses default' {
        $lines = New-Report @(, @('Some.Other.Assembly', 'Some.Other.Type', 'src/Other/Type.cs', @('1:1', '2:1', '3:1', '4:1', '5:1', '6:1', '7:0')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'Some.Other.Assembly'

        $row.Group | Should -Be 'default'
        $row.LineThreshold | Should -Be 85
        $row.BranchThreshold | Should -Be 75
        $row.Passed | Should -BeTrue
    }

    It 'web group matched by source path' {
        $lines = New-Report @(, @('app', 'App.tsx', 'src/Web/prismrag-web/src/app/App.tsx', @('1:1', '2:1', '3:1', '4:1', '5:0')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'src/Web/prismrag-web'

        $row.Group | Should -Be 'web'
        $row.LinePercent | Should -Be 80
        $row.Passed | Should -BeTrue
    }

    It 'web workspace below threshold fails' {
        $lines = New-Report @(, @('app', 'App.tsx', 'src/Web/prismrag-web/src/app/App.tsx', @('1:1', '2:0', '3:0')))

        (Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'src/Web/prismrag-web').Passed | Should -BeFalse
    }

    It 'excluded web files (tests, generated types) ignored' {
        $lines = New-Report @(
            @('app', 'App.tsx', 'src/Web/prismrag-web/src/app/App.tsx', @('1:1')),
            @('app', 'App.test.tsx', 'src/Web/prismrag-web/src/app/App.test.tsx', @('1:0')),
            @('api', 'schema.d.ts', 'src/Web/prismrag-web/src/api/schema.d.ts', @('1:0')),
            @('test', 'setup.ts', 'src/Web/prismrag-web/src/test/setup.ts', @('1:0')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'src/Web/prismrag-web'

        $row.Lines | Should -Be 1
        $row.Passed | Should -BeTrue
    }

    It 'counts a line once when the report lists it under two classes of the same file' {
        $lines = New-Report @(
            @('PrismRag.Api', 'PrismRag.Api.Result', 'src/Hosts/PrismRag.Api/Result.cs', @('1:0', '2:1:1/2')),
            @('PrismRag.Api', 'PrismRag.Api.Result<T>', 'src/Hosts/PrismRag.Api/Result.cs', @('1:1', '2:0:2/2', '3:1')))

        $row = Get-Row (Measure-Coverage -Lines $lines -Thresholds $script:Thresholds) 'PrismRag.Api'

        $row.Lines | Should -Be 3
        $row.LinePercent | Should -Be 100
        $row.Branches | Should -Be 2
        $row.BranchPercent | Should -Be 100
    }

    It 'treats a unit without coverable lines as nothing to report' {
        (Measure-Coverage -Lines @() -Thresholds $script:Thresholds).Count | Should -Be 0
    }
}

Describe 'Changed-line coverage' {
    BeforeAll {
        $script:Diff = @'
diff --git a/Prism-RAG/src/Hosts/PrismRag.Api/Health.cs b/Prism-RAG/src/Hosts/PrismRag.Api/Health.cs
--- a/Prism-RAG/src/Hosts/PrismRag.Api/Health.cs
+++ b/Prism-RAG/src/Hosts/PrismRag.Api/Health.cs
@@ -9,0 +10,3 @@ namespace PrismRag.Api;
+added
+added
+added
@@ -20 +23 @@
+changed
@@ -30,2 +32,0 @@
diff --git a/Prism-RAG/src/Web/prismrag-web/src/app/App.tsx b/Prism-RAG/src/Web/prismrag-web/src/app/App.tsx
--- a/Prism-RAG/src/Web/prismrag-web/src/app/App.tsx
+++ b/Prism-RAG/src/Web/prismrag-web/src/app/App.tsx
@@ -1,0 +2,2 @@
+added
+added
diff --git a/README.md b/README.md
--- a/README.md
+++ b/README.md
@@ -1 +1 @@
+changed
diff --git a/Prism-RAG/old.cs b/Prism-RAG/old.cs
--- a/Prism-RAG/old.cs
+++ /dev/null
@@ -1,3 +0,0 @@
'@
    }

    It 'reads added and changed line numbers from a unified diff, for source files only' {
        $changed = Get-ChangedLines $script:Diff

        $changed.Keys | Sort-Object | Should -Be @('Prism-RAG/src/Hosts/PrismRag.Api/Health.cs', 'Prism-RAG/src/Web/prismrag-web/src/app/App.tsx')
        @($changed['Prism-RAG/src/Hosts/PrismRag.Api/Health.cs'] | Sort-Object) | Should -Be @(10, 11, 12, 23)
        @($changed['Prism-RAG/src/Web/prismrag-web/src/app/App.tsx'] | Sort-Object) | Should -Be @(2, 3)
    }

    It 'changed-line coverage below 90 % fails' {
        $lines = New-Report @(, @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('1:0', '10:1', '11:1', '12:0', '23:0')))

        $result = Measure-ChangedLineCoverage -Lines $lines -Changed (Get-ChangedLines $script:Diff) -Thresholds $script:Thresholds -PathPrefix 'Prism-RAG/'

        $result.Coverable | Should -Be 4
        $result.Covered | Should -Be 2
        $result.Passed | Should -BeFalse
        $result.Uncovered | Should -Be @('src/Hosts/PrismRag.Api/Health.cs:12', 'src/Hosts/PrismRag.Api/Health.cs:23')
    }

    It 'changed TypeScript lines counted' {
        $lines = New-Report @(
            @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('10:1', '11:1', '12:1', '23:1')),
            @('app', 'App.tsx', 'src/Web/prismrag-web/src/app/App.tsx', @('2:1', '3:1', '9:0')))

        $result = Measure-ChangedLineCoverage -Lines $lines -Changed (Get-ChangedLines $script:Diff) -Thresholds $script:Thresholds -PathPrefix 'Prism-RAG/'

        $result.Coverable | Should -Be 6
        $result.Covered | Should -Be 6
        $result.Passed | Should -BeTrue
    }

    It 'passes when no changed line is coverable' {
        $result = Measure-ChangedLineCoverage -Lines @() -Changed (Get-ChangedLines $script:Diff) -Thresholds $script:Thresholds

        $result.Coverable | Should -Be 0
        $result.Passed | Should -BeTrue
    }

    It 'ignores changed lines in excluded files' {
        $diff = "+++ b/Prism-RAG/src/Hosts/PrismRag.Api/Program.cs`n@@ -0,0 +1,2 @@"
        $lines = New-Report @(, @('PrismRag.Api', 'Program', 'src/Hosts/PrismRag.Api/Program.cs', @('1:0', '2:0')))

        (Measure-ChangedLineCoverage -Lines $lines -Changed (Get-ChangedLines $diff) -Thresholds $script:Thresholds -PathPrefix 'Prism-RAG/').Coverable | Should -Be 0
    }
}

Describe 'Reading reports and thresholds' {
    It 'malformed report fails with a clear message' {
        $path = Join-Path $TestDrive 'broken.xml'
        Set-Content -LiteralPath $path -Value '<coverage><packages>'

        { Read-CoverageReport -Path $path -SolutionRoot $script:Root } | Should -Throw '*not well-formed XML*'
    }

    It 'a report that is not Cobertura fails with a clear message' {
        $path = Join-Path $TestDrive 'other.xml'
        Set-Content -LiteralPath $path -Value '<results />'

        { Read-CoverageReport -Path $path -SolutionRoot $script:Root } | Should -Throw '*not a Cobertura report*'
    }

    It 'a missing report says how to produce one' {
        { Read-CoverageReport -Path (Join-Path $TestDrive 'none.xml') -SolutionRoot $script:Root } | Should -Throw '*build.ps1 coverage*'
    }

    It 'a missing or invalid thresholds file fails clearly' {
        $path = Join-Path $TestDrive 'thresholds.json'
        Set-Content -LiteralPath $path -Value '{ not json'

        { Read-CoverageThresholds -Path $path } | Should -Throw '*not valid JSON*'
        { Read-CoverageThresholds -Path (Join-Path $TestDrive 'none.json') } | Should -Throw '*does not exist*'
    }

    It 'the committed thresholds file is valid and has the documented shape' {
        $thresholds = Read-CoverageThresholds -Path (Join-Path $PSScriptRoot '../../build/coverage-thresholds.json')

        $thresholds['default']['line'] | Should -Be 85
        $thresholds['default']['branch'] | Should -Be 75
        $thresholds['changedLines']['line'] | Should -Be 90
        $thresholds['groups']['core']['line'] | Should -Be 95
        $thresholds['groups']['core']['assemblies'] | Should -Contain 'PrismRag.SharedKernel'
        $thresholds['groups']['web']['paths'] | Should -Contain 'src/Clients/prismrag-client-ts/src/**'
    }
}

Describe 'Globs' {
    It 'matches <Value> against <Glob>: <Expected>' -ForEach @(
        @{ Value = 'src/Web/prismrag-web/src/app/App.tsx'; Glob = 'src/Web/prismrag-web/src/**'; Expected = $true }
        @{ Value = 'src/Web/prismrag-web/package.json'; Glob = 'src/Web/prismrag-web/src/**'; Expected = $false }
        @{ Value = 'src/a/Program.cs'; Glob = '**/Program.cs'; Expected = $true }
        @{ Value = 'Program.cs'; Glob = '**/Program.cs'; Expected = $true }
        @{ Value = 'src/a/MyProgram.cs'; Glob = '**/Program.cs'; Expected = $false }
        @{ Value = 'PrismRag.Plugins.Search.Postgres'; Glob = 'PrismRag.Plugins.*'; Expected = $true }
        @{ Value = 'PrismRag.Api.Tests'; Glob = '*.Tests'; Expected = $true }
        @{ Value = 'PrismRag.Testing'; Glob = '*.Tests'; Expected = $false }
        @{ Value = 'src\Hosts\Api\Routes.g.cs'; Glob = '**/*.g.cs'; Expected = $true }
    ) {
        Test-Glob $Value @($Glob) | Should -Be $Expected
    }
}

Describe 'Format-CoverageTable' {
    It 'prints one row per unit and the changed-line result' {
        $lines = New-Report @(, @('PrismRag.Api', 'PrismRag.Api.Health', 'src/Hosts/PrismRag.Api/Health.cs', @('1:1', '2:0')))
        $rows = Measure-Coverage -Lines $lines -Thresholds $script:Thresholds
        $changed = [pscustomobject]@{ Covered = 9; Coverable = 10; Percent = 90; Threshold = 90; Passed = $true }

        $table = Format-CoverageTable -Rows $rows -ChangedLines $changed

        ($table -join "`n") | Should -Match '\| PrismRag\.Api \| default \| 50 % \| 85 % \|.*\*\*FAIL\*\*'
        $table[-1] | Should -Match 'Changed lines: 9 of 10 .* pass'
    }

    It 'says so when there is no coverable code' {
        (Format-CoverageTable -Rows @()) -join "`n" | Should -Match 'no coverable code'
    }
}
