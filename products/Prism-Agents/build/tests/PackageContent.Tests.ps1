# Pester 3 tests of the package gates (build/scripts/Release.psm1, WP-9.6; the cases of PackageContentTests and of the gate on signatures):
# the content of a package and of its symbol package, the licence expression and the notices in it, the stamping that makes two packs
# byte-identical, the comparison of two packs, the signatures, and the bill of materials of one package.
# Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Release.psm1') -Force
Add-Type -AssemblyName System.IO.Compression

function New-TestPackage {
    param([string] $Path, [hashtable] $Entries, [string] $Licence = 'Apache-2.0', [string] $Readme = 'README.md', [DateTimeOffset] $Time = [DateTimeOffset]::new(2026, 12, 23, 10, 0, 0, [TimeSpan]::Zero), [switch] $Tool)
    $nuspec = @"
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>PrismAI.Agents.Sample</id>
    <version>1.0.0</version>
    <authors>Prism AI suite</authors>
    <license type="expression">$Licence</license>
    $(if ($Readme) { "<readme>$Readme</readme>" })
    <description>A sample.</description>
    <repository type="git" url="https://example.invalid/r.git" commit="0123456789abcdef" />
    $(if ($Tool) { '<packageTypes><packageType name="DotnetTool" /></packageTypes>' })
  </metadata>
</package>
"@
    $all = [ordered]@{ '_rels/.rels' = '<Relationships />'; 'PrismAI.Agents.Sample.nuspec' = $nuspec; '[Content_Types].xml' = '<Types />'; 'package/services/metadata/core-properties/nuget.psmdcp' = '<coreProperties />' }
    foreach ($k in $Entries.Keys) { $all[$k] = $Entries[$k] }
    $file = [System.IO.File]::Create($Path)
    $zip = [System.IO.Compression.ZipArchive]::new($file, [System.IO.Compression.ZipArchiveMode]::Create)
    foreach ($k in $all.Keys) {
        $e = $zip.CreateEntry($k); $e.LastWriteTime = $Time
        $w = [System.IO.StreamWriter]::new($e.Open()); $w.Write($all[$k]); $w.Dispose()
    }
    $zip.Dispose(); $file.Dispose()
    $Path
}

$complete = [ordered]@{
    'lib/net11.0/Prism.Agents.Sample.dll' = 'MZ'; 'lib/net11.0/Prism.Agents.Sample.xml' = '<doc />'; 'README.md' = '# PrismAI.Agents.Sample'
    'LICENSE' = 'Apache License'; 'NOTICE' = 'Prism-Agents'; 'THIRD-PARTY-NOTICES.txt' = "Third-party packages`nNpgsql 10.0.4 - PostgreSQL`n"
}

Describe 'Test-PackageContent' {
    It 'passes a package with its assembly, documentation file, README and notices, and nothing else' {
        $p = New-TestPackage "$TestDrive/ok.nupkg" $complete
        @(Test-PackageContent -Path $p -AssemblyName 'Prism.Agents.Sample' -Notices "Third-party packages`nNpgsql 10.0.4 - PostgreSQL`n" -RequireLicenceFile).Count | Should Be 0
    }

    It 'fails a package that holds anything else' {
        $entries = [ordered]@{} + $complete; $entries['lib/net11.0/appsettings.json'] = '{}'; $entries['content/secret.txt'] = 'x'
        $problems = @(Test-PackageContent -Path (New-TestPackage "$TestDrive/extra.nupkg" $entries) -AssemblyName 'Prism.Agents.Sample')
        $problems.Count | Should Be 2
        ($problems -join '|') | Should Match 'holds lib/net11.0/appsettings.json'
        ($problems -join '|') | Should Match 'holds content/secret.txt'
    }

    It 'fails a package without its README, documentation file or notices' {
        $entries = [ordered]@{} + $complete; $entries.Remove('README.md'); $entries.Remove('lib/net11.0/Prism.Agents.Sample.xml'); $entries.Remove('THIRD-PARTY-NOTICES.txt')
        $problems = @(Test-PackageContent -Path (New-TestPackage "$TestDrive/lacking.nupkg" $entries -Readme '') -AssemblyName 'Prism.Agents.Sample')
        ($problems -join '|') | Should Match 'lacks lib/net11.0/Prism.Agents.Sample.xml'
        ($problems -join '|') | Should Match 'lacks README.md'
        ($problems -join '|') | Should Match 'lacks THIRD-PARTY-NOTICES.txt'
        ($problems -join '|') | Should Match 'does not declare README.md'
    }

    It 'fails a package that does not declare Apache-2.0' {
        $problems = @(Test-PackageContent -Path (New-TestPackage "$TestDrive/mit.nupkg" $complete -Licence 'MIT') -AssemblyName 'Prism.Agents.Sample')
        $problems | Should Be 'mit.nupkg: does not declare the licence expression Apache-2.0'
    }

    It 'fails a package whose notices are not the current ones' {
        $problems = @(Test-PackageContent -Path (New-TestPackage "$TestDrive/stale.nupkg" $complete) -AssemblyName 'Prism.Agents.Sample' -Notices "Third-party packages`nNpgsql 10.0.5 - PostgreSQL`n")
        $problems | Should Match 'is not the current one'
    }

    It 'passes a symbol package with the symbols alone, and fails one with more' {
        $p = New-TestPackage "$TestDrive/ok.snupkg" ([ordered]@{ 'lib/net11.0/Prism.Agents.Sample.pdb' = 'BSJB' })
        @(Test-PackageContent -Path $p -AssemblyName 'Prism.Agents.Sample').Count | Should Be 0
        $q = New-TestPackage "$TestDrive/bad.snupkg" ([ordered]@{ 'lib/net11.0/Prism.Agents.Sample.pdb' = 'BSJB'; 'lib/net11.0/Prism.Agents.Sample.dll' = 'MZ' })
        @(Test-PackageContent -Path $q -AssemblyName 'Prism.Agents.Sample')[0] | Should Match 'holds lib/net11.0/Prism.Agents.Sample.dll'
    }
}

Describe 'Set-ZipTimestamp and Compare-PackageFolders' {
    It 'makes two packs of the same content byte-identical, and keeps the content' {
        New-Item -ItemType Directory "$TestDrive/one", "$TestDrive/two" -Force | Out-Null
        $a = New-TestPackage "$TestDrive/one/PrismAI.Agents.Sample.1.0.0.nupkg" $complete -Time ([DateTimeOffset]::new(2026, 12, 23, 10, 0, 0, [TimeSpan]::Zero))
        $b = New-TestPackage "$TestDrive/two/PrismAI.Agents.Sample.1.0.0.nupkg" $complete -Time ([DateTimeOffset]::new(2026, 12, 23, 11, 17, 3, [TimeSpan]::FromHours(2)))
        @((Compare-PackageFolders -First "$TestDrive/one" -Second "$TestDrive/two").Differences).Count | Should Be 1
        $stamp = [DateTimeOffset]::Parse('2026-12-20T08:30:01+01:00')
        Set-ZipTimestamp -Path $a -Timestamp $stamp; Set-ZipTimestamp -Path $b -Timestamp $stamp
        $same = Compare-PackageFolders -First "$TestDrive/one" -Second "$TestDrive/two"
        $same.Count | Should Be 1
        @($same.Differences).Count | Should Be 0
        Get-PackageEntryText -Path $a -Entry 'README.md' | Should Be '# PrismAI.Agents.Sample'
        (Get-PackageEntries -Path $a) -join ',' | Should Be ((Get-PackageEntries -Path (New-TestPackage "$TestDrive/order.nupkg" $complete)) -join ',')
    }

    It 'names a package that is in one pack only' {
        New-Item -ItemType Directory "$TestDrive/three" -Force | Out-Null
        (Compare-PackageFolders -First "$TestDrive/one" -Second "$TestDrive/three").Differences | Should Match 'only in the first pack'
    }
}

Describe 'Test-PackageSignatures' {
    It 'reports an unsigned package, and refuses it when signatures are required' {
        $unsigned = New-TestPackage "$TestDrive/unsigned.nupkg" $complete
        $report = Test-PackageSignatures -Paths @($unsigned)
        $report.Unsigned | Should Be 'unsigned.nupkg'
        $report.Passed | Should Be $true
        (Test-PackageSignatures -Paths @($unsigned) -Required).Passed | Should Be $false
    }

    It 'passes a package that carries a signature' {
        $entries = [ordered]@{} + $complete; $entries['.signature.p7s'] = 'PKCS7'
        $signed = New-TestPackage "$TestDrive/signed.nupkg" $entries
        (Test-PackageSignatures -Paths @($signed) -Required).Passed | Should Be $true
        @(Test-PackageContent -Path $signed -AssemblyName 'Prism.Agents.Sample').Count | Should Be 0
    }
}

Describe 'ConvertTo-PackageBom' {
    It 'makes the package the subject of the bill of materials of its consumer' {
        $bom = [ordered]@{
            bomFormat = 'CycloneDX'; specVersion = '1.7'
            metadata = [ordered]@{ component = [ordered]@{ type = 'library'; 'bom-ref' = 'consumer'; name = 'PrismAI.Agents.Sample' } }
            components = @(
                [ordered]@{ type = 'library'; 'bom-ref' = 'pkg:nuget/PrismAI.Agents.Sample@1.0.0'; name = 'PrismAI.Agents.Sample'; version = '1.0.0'; purl = 'pkg:nuget/PrismAI.Agents.Sample@1.0.0' },
                [ordered]@{ type = 'library'; 'bom-ref' = 'pkg:nuget/Npgsql@10.0.4'; name = 'Npgsql'; version = '10.0.4'; purl = 'pkg:nuget/Npgsql@10.0.4' })
            dependencies = @(
                [ordered]@{ ref = 'consumer'; dependsOn = @('pkg:nuget/PrismAI.Agents.Sample@1.0.0') },
                [ordered]@{ ref = 'pkg:nuget/PrismAI.Agents.Sample@1.0.0'; dependsOn = @('pkg:nuget/Npgsql@10.0.4') },
                [ordered]@{ ref = 'pkg:nuget/Npgsql@10.0.4'; dependsOn = @() })
        }
        $bom | ConvertTo-Json -Depth 10 | Set-Content "$TestDrive/bom.json"
        $result = ConvertTo-PackageBom -Path "$TestDrive/bom.json" -PackageId 'PrismAI.Agents.Sample' -Version '1.0.0'
        $result.Components | Should Be 1
        $written = Get-Content "$TestDrive/bom.json" -Raw | ConvertFrom-Json
        $written.metadata.component.purl | Should Be 'pkg:nuget/PrismAI.Agents.Sample@1.0.0'
        $written.components[0].name | Should Be 'Npgsql'
        @($written.dependencies | Where-Object ref -eq 'consumer').Count | Should Be 0
        @($written.dependencies | Where-Object ref -eq 'pkg:nuget/PrismAI.Agents.Sample@1.0.0')[0].dependsOn | Should Be 'pkg:nuget/Npgsql@10.0.4'
    }
}

Describe 'A .NET tool package' {
    $deps = @'
{
  "runtimeTarget": { "name": ".NETCoreApp,Version=v11.0" },
  "libraries": {
    "Prism.Agents.Sample/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
    "Npgsql/11.0.0": { "type": "package", "serviceable": true, "sha512": "sha512-x" },
    "PrismAI.Agents/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
    "Prism.Agents/1.0.0.0": { "type": "reference", "serviceable": false, "sha512": "" }
  }
}
'@
    $tool = [ordered]@{
        'tools/net11.0/any/Prism.Agents.Sample.dll' = 'MZ'; 'tools/net11.0/any/Prism.Agents.Sample.deps.json' = $deps
        'tools/net11.0/any/DotnetToolSettings.xml' = '<DotNetCliTool Version="1"><Commands><Command Name="sample" EntryPoint="Prism.Agents.Sample.dll" Runner="dotnet" /></Commands></DotNetCliTool>'
        'tools/net11.0/any/Npgsql.dll' = 'MZ'; 'tools/net11.0/any/Prism.Agents.dll' = 'MZ'; 'tools/net11.0/any/Prism.Agents.Sample.runtimeconfig.json' = '{}'
        'README.md' = '# PrismAI.Agents.Sample'; 'LICENSE' = 'Apache License'; 'NOTICE' = 'Prism-Agents'; 'THIRD-PARTY-NOTICES.txt' = "Third-party packages`n"
    }

    It 'is told from a library by its package type' {
        Test-ToolPackage -Path (New-TestPackage "$TestDrive/tool.nupkg" $tool -Tool) | Should Be $true
        Test-ToolPackage -Path (New-TestPackage "$TestDrive/library.nupkg" $complete) | Should Be $false
    }

    It 'passes with its program, what it runs with under tools/, its README and notices, and fails without its tool settings or with anything outside tools/' {
        @(Test-PackageContent -Path (New-TestPackage "$TestDrive/tool-ok.nupkg" $tool -Tool) -AssemblyName 'Prism.Agents.Sample' -RequireLicenceFile).Count | Should Be 0
        $entries = [ordered]@{} + $tool; $entries.Remove('tools/net11.0/any/DotnetToolSettings.xml'); $entries['content/extra.txt'] = 'x'
        $problems = @(Test-PackageContent -Path (New-TestPackage "$TestDrive/tool-bad.nupkg" $entries -Tool) -AssemblyName 'Prism.Agents.Sample') -join '|'
        $problems | Should Match 'lacks tools/net11.0/any/DotnetToolSettings.xml'
        $problems | Should Match 'holds content/extra.txt'
    }

    It 'has a symbol package of the symbols under tools/ alone' {
        $p = New-TestPackage "$TestDrive/tool.snupkg" ([ordered]@{ 'tools/net11.0/any/Prism.Agents.Sample.pdb' = 'BSJB'; 'tools/net11.0/any/Prism.Agents.pdb' = 'BSJB' })
        @(Test-PackageContent -Path $p -AssemblyName 'Prism.Agents.Sample').Count | Should Be 0
        $q = New-TestPackage "$TestDrive/tool-bad.snupkg" ([ordered]@{ 'tools/net11.0/any/Prism.Agents.Sample.pdb' = 'BSJB'; 'tools/net11.0/any/Prism.Agents.Sample.dll' = 'MZ' })
        @(Test-PackageContent -Path $q -AssemblyName 'Prism.Agents.Sample')[0] | Should Match 'holds tools/net11.0/any/Prism.Agents.Sample.dll'
    }

    It 'runs with the packages its deps.json names: the third-party ones at their versions and those of Prism-Agents at its own, not itself' {
        $found = @(Get-ToolDependencies -Path (New-TestPackage "$TestDrive/tool-deps.nupkg" $tool -Tool))
        ($found | ForEach-Object { "$($_.Id) $($_.Version)" }) -join ',' | Should Be 'Npgsql 11.0.0,PrismAI.Agents 1.0.0'
    }

    It 'gets a consumer that references what it runs with, each at its own version' {
        $project = New-ConsumerProject -Path "$TestDrive/consumer" -Name 'PackageCheck.Tool' -References @([pscustomobject]@{ Id = 'Npgsql'; Version = '11.0.0' }, [pscustomobject]@{ Id = 'PrismAI.Agents'; Version = '1.0.0-rc.1' })
        $text = Get-Content $project -Raw
        $text | Should Match '<PackageReference Include="Npgsql" Version="11.0.0" />'
        $text | Should Match '<PackageReference Include="PrismAI.Agents" Version="1.0.0-rc.1" />'
    }
}
