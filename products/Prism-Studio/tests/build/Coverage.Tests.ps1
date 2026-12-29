# Tests of which coverage reports the merge takes, and of the refusal of a tier run with -NoBuild over binaries older than the source
# (Gates.psm1: Write-CoverageSources, Test-CoverageReportCurrent, Merge-Coverage, Get-OutdatedBinaries). Pester 3: Invoke-Pester tests/build.
# Each test builds a small product in TestDrive and compiles its assemblies with the C# compiler PowerShell itself carries, so that their PDBs
# name the sources by checksum exactly as a build's do.
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
Import-Module (Join-Path $root 'build/scripts/Gates.psm1') -Force
Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll'), (Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll')

# Compiles the given sources into <Folder>/<Name>.dll with a portable <Name>.pdb, as the build does.
function New-TestAssembly([string] $Folder, [string] $Name, [string[]] $Sources) {
    New-Item -ItemType Directory -Force $Folder | Out-Null
    $trees = foreach ($source in $Sources) {
        $bytes = [System.IO.File]::ReadAllBytes($source)
        $text = [Microsoft.CodeAnalysis.Text.SourceText]::From($bytes, $bytes.Length, [System.Text.Encoding]::UTF8, [Microsoft.CodeAnalysis.Text.SourceHashAlgorithm]::Sha256, $false, $true)
        [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($text, $null, $source, [System.Threading.CancellationToken]::None)
    }
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
    $references = [Microsoft.CodeAnalysis.MetadataReference[]] @([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile([object].Assembly.Location))
    $compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($Name, [Microsoft.CodeAnalysis.SyntaxTree[]] @($trees), $references, $options)
    $emit = [Microsoft.CodeAnalysis.Emit.EmitOptions]::new().WithDebugInformationFormat([Microsoft.CodeAnalysis.Emit.DebugInformationFormat]::PortablePdb)
    $pe = [System.IO.File]::Create((Join-Path $Folder "$Name.dll")); $pdb = [System.IO.File]::Create((Join-Path $Folder "$Name.pdb"))
    try { $result = $compilation.Emit($pe, $pdb, $null, $null, $null, $emit) } finally { $pe.Dispose(); $pdb.Dispose() }
    if (-not $result.Success) { throw "The test assembly $Name did not compile: $($result.Diagnostics -join '; ')" }
}

function Write-Source([string] $Path, [string] $Text) {
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    [System.IO.File]::WriteAllText($Path, $Text)
}

# A product of one library (Lib), a library its tests load but no report measures (Other), a test project, and a host the tests start as a
# process (as the end-to-end tier starts Prism.Studio.Host), each built into the outputs build.ps1 runs.
function New-Product {
    $product = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
    # The libraries name their assemblies, as the command line's project does (prism-studio).
    Write-Source (Join-Path $product 'src/Lib/Lib.csproj') '<Project><PropertyGroup><AssemblyName>Prism.Studio.Lib</AssemblyName></PropertyGroup></Project>'
    Write-Source (Join-Path $product 'src/Other/Other.csproj') '<Project><PropertyGroup><AssemblyName>Prism.Studio.Other</AssemblyName></PropertyGroup></Project>'
    foreach ($project in 'tests/Lib.Tests/Lib.Tests', 'hosts/Host/Host') { Write-Source (Join-Path $product "$project.csproj") '<Project />' }
    Write-Source (Join-Path $product 'src/Lib/Lib.cs') "public static class Lib { public static int Value() => 1; }"
    Write-Source (Join-Path $product 'src/Other/Other.cs') "public static class Other { public static int Value() => 2; }"
    Write-Source (Join-Path $product 'tests/Lib.Tests/LibTests.cs') "public static class LibTests { public static int Run() => 3; }"
    Write-Source (Join-Path $product 'hosts/Host/Program.cs') "public static class Program { public static int Main() => 0; }"
    Build-Product $product
    return $product
}

# The build: every assembly into the test project's output, the host into its own, as build.ps1 build leaves them.
function Build-Product([string] $Product) {
    $tests = Join-Path $Product 'tests/Lib.Tests/bin/Debug/net11.0'
    New-TestAssembly $tests 'Prism.Studio.Lib' (Join-Path $Product 'src/Lib/Lib.cs')
    New-TestAssembly $tests 'Prism.Studio.Other' (Join-Path $Product 'src/Other/Other.cs')
    New-TestAssembly $tests 'Lib.Tests' (Join-Path $Product 'tests/Lib.Tests/LibTests.cs')
    New-TestAssembly (Join-Path $Product 'hosts/Host/bin/Debug/net11.0') 'Host' (Join-Path $Product 'hosts/Host/Program.cs')
    Set-Content (Join-Path $tests 'Host.runtimeconfig.json') '{}'
    Set-Content (Join-Path $tests 'Lib.Tests.runtimeconfig.json') '{}'
}

# A cobertura report of the given packages under TestResults/<tier>.
function New-Report([string] $Product, [string] $Tier, [string[]] $Packages) {
    $folder = Join-Path $Product "TestResults/$Tier"
    New-Item -ItemType Directory -Force $folder | Out-Null
    $report = Join-Path $folder "Lib.Tests.$Tier.cobertura.xml"
    $body = foreach ($package in $Packages) {
        "<package name=`"$package`" line-rate=`"1`"><classes><class name=`"$package`" filename=`"$Product/src/$package.cs`"><lines><line number=`"1`" hits=`"1`" branch=`"False`" /></lines></class></classes></package>"
    }
    Set-Content $report "<?xml version=`"1.0`"?><coverage><packages>$($body -join '')</packages></coverage>"
    return $report
}

# What build.ps1 does around one test project's run: read the binaries, run, record the report's sources.
function Invoke-RecordedRun([string] $Product, [string] $Tier, [string[]] $Packages, [scriptblock] $During = {}) {
    $assemblies = Get-ProductAssemblies -Root $Product
    $binaries = Get-RunBinaries -Root $Product -TestProject 'Lib.Tests' -Assemblies $assemblies
    & $During
    $report = New-Report $Product $Tier $Packages
    Write-CoverageSources -Report $report -TestProject 'Lib.Tests' -Binaries $binaries -Assemblies $assemblies
    return $report
}

Describe 'the sources recorded beside a coverage report' {
    It 'names the sources of the assemblies the report measured and of the test project, and no other' {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'unit' 'Prism.Studio.Lib'
        $record = Get-Content (Get-CoverageSourcesPath $report) -Raw | ConvertFrom-Json
        @($record.assemblies) | Should Be @('Lib.Tests', 'Prism.Studio.Lib')
        $paths = @($record.sources.PSObject.Properties.Name)
        $paths | Should Be @('src/Lib/Lib.cs', 'tests/Lib.Tests/LibTests.cs')
        $record.sources.'src/Lib/Lib.cs' | Should Be ('SHA256:' + (Get-FileHash (Join-Path $product 'src/Lib/Lib.cs') -Algorithm SHA256).Hash)
    }

    It "takes an assembly that only a program the tests start loads from that program's output" {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'e2e' 'Prism.Studio.Lib', 'Host'
        $record = Get-Content (Get-CoverageSourcesPath $report) -Raw | ConvertFrom-Json
        @($record.sources.PSObject.Properties.Name) -contains 'hosts/Host/Program.cs' | Should Be $true
        @($record.unresolved).Count | Should Be 0
    }

    It 'reads a source path that a build in CI mapped to /_/ as the repository root' {
        $product = Join-Path $TestDrive 'repository/products/Product'
        ConvertTo-ProductPath -Root $product -Name '/_/products/Product/src/Lib/Lib.cs' | Should Be 'src/Lib/Lib.cs'
        ConvertTo-ProductPath -Root $product -Name (Join-Path $product 'src\Lib\Lib.cs') | Should Be 'src/Lib/Lib.cs'
    }
}

Describe 'which reports the coverage merge takes' {
    It 'keeps a report while the sources it measured are unchanged, however old it is' {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'unit' 'Prism.Studio.Lib'
        (Get-Item $report).LastWriteTimeUtc = [datetime]::UtcNow.AddDays(-30)
        Get-ChildItem $product -Recurse -Filter *.cs | ForEach-Object { $_.LastWriteTimeUtc = [datetime]::UtcNow }
        Test-CoverageReportCurrent -Root $product -Report $report | Should BeNullOrEmpty
    }

    It 'leaves out a report once a source it measured changes' {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'unit' 'Prism.Studio.Lib'
        Add-Content (Join-Path $product 'src/Lib/Lib.cs') '// moved'
        Test-CoverageReportCurrent -Root $product -Report $report | Should Match 'src/Lib/Lib\.cs'
    }

    It 'leaves out a report once its tests change' {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'unit' 'Prism.Studio.Lib'
        Add-Content (Join-Path $product 'tests/Lib.Tests/LibTests.cs') '// another test'
        Test-CoverageReportCurrent -Root $product -Report $report | Should Match 'LibTests\.cs'
    }

    It 'keeps the report of a tier whose sources did not change when another source does' {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'component' 'Prism.Studio.Lib'
        Add-Content (Join-Path $product 'src/Other/Other.cs') '// changed'
        Build-Product $product
        Test-CoverageReportCurrent -Root $product -Report $report | Should BeNullOrEmpty
    }

    It 'leaves out a report written after a change by a run over binaries built before it (a tier run with -NoBuild over old binaries)' {
        $product = New-Product
        $report = Invoke-RecordedRun $product 'runtime' 'Prism.Studio.Lib' -During { Add-Content (Join-Path $product 'src/Lib/Lib.cs') '// edited before the run' }
        (Get-Item $report).LastWriteTimeUtc | Should BeGreaterThan (Get-Item (Join-Path $product 'src/Lib/Lib.cs')).LastWriteTimeUtc.AddSeconds(-1)
        Test-CoverageReportCurrent -Root $product -Report $report | Should Match 'src/Lib/Lib\.cs'
    }

    It 'leaves out a report with no record of its sources, or one that measured an assembly without symbols' {
        $product = New-Product
        $bare = New-Report $product 'contract' 'Prism.Studio.Lib'
        Test-CoverageReportCurrent -Root $product -Report $bare | Should Match 'no record'
        Remove-Item (Join-Path $product 'hosts/Host/bin/Debug/net11.0/Host.pdb')
        $report = Invoke-RecordedRun $product 'e2e' 'Prism.Studio.Lib', 'Host'
        Test-CoverageReportCurrent -Root $product -Report $report | Should Match 'no symbols of Host'
    }

    It 'merges the current reports and leaves out the stale ones' {
        $product = New-Product
        Invoke-RecordedRun $product 'unit' 'Prism.Studio.Lib' | Out-Null
        Invoke-RecordedRun $product 'component' 'Prism.Studio.Other' | Out-Null
        Add-Content (Join-Path $product 'src/Other/Other.cs') '// changed'
        Merge-Coverage -Root $product
        $summary = @(Get-Content (Join-Path $product 'build/coverage/summary.json') -Raw | ConvertFrom-Json)
        @($summary | ForEach-Object Package) | Should Be @('Prism.Studio.Lib')
    }

    It 'fails when no report is of the current sources' {
        $product = New-Product
        Invoke-RecordedRun $product 'unit' 'Prism.Studio.Lib' | Out-Null
        Add-Content (Join-Path $product 'src/Lib/Lib.cs') '// changed'
        { Merge-Coverage -Root $product } | Should Throw 'of the current sources'
    }
}

Describe 'binaries older than the source' {
    It 'finds none after a build' {
        $product = New-Product
        (Get-OutdatedBinaries -Root $product -TestProjects 'Lib.Tests').Count | Should Be 0
    }

    It "names a changed source of an assembly in the test project's output, and one of a program it starts" {
        $product = New-Product
        Add-Content (Join-Path $product 'src/Other/Other.cs') '// changed'
        Add-Content (Join-Path $product 'hosts/Host/Program.cs') '// changed'
        $outdated = Get-OutdatedBinaries -Root $product -TestProjects 'Lib.Tests'
        @($outdated['Lib.Tests']) | Should Be @('hosts/Host/Program.cs', 'src/Other/Other.cs')
        Build-Product $product
        (Get-OutdatedBinaries -Root $product -TestProjects 'Lib.Tests').Count | Should Be 0
    }

    It 'takes a source whose file time changed but whose bytes did not as current' {
        $product = New-Product
        (Get-Item (Join-Path $product 'src/Lib/Lib.cs')).LastWriteTimeUtc = [datetime]::UtcNow.AddHours(1)
        (Get-OutdatedBinaries -Root $product -TestProjects 'Lib.Tests').Count | Should Be 0
    }

    It 'makes a tier run with -NoBuild refuse them, naming the change' {
        $product = New-Product
        foreach ($file in 'build.ps1', 'Directory.Build.props') { Copy-Item (Join-Path $root $file) $product }
        New-Item -ItemType Directory -Force (Join-Path $product 'build') | Out-Null
        Copy-Item (Join-Path $root 'build/scripts') (Join-Path $product 'build') -Recurse
        # The executable is never started: the check comes first.
        Set-Content (Join-Path $product "tests/Lib.Tests/bin/Debug/net11.0/$($IsWindows ? 'Lib.Tests.exe' : 'Lib.Tests')") ''
        Add-Content (Join-Path $product 'src/Lib/Lib.cs') '// edited after the build'
        # The error is wrapped to the console's width: its words are compared with the spaces between them made one.
        $output = (& pwsh -NoProfile -File (Join-Path $product 'build.ps1') test-unit -NoBuild 2>&1 | Out-String) -replace '\s+', ' '
        $LASTEXITCODE | Should Not Be 0
        $output | Should Match 'older than the source'
        $output | Should Match 'tests/Lib.Tests: built before a change of src/Lib/Lib\.cs'
        Test-Path (Join-Path $product 'TestResults/unit') | Should Be $false
    }
}
