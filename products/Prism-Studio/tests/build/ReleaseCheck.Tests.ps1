# ReleaseCheckTests (T12.7): the release check finds nothing in a complete release, and fails for each kind of gap, one at a time: a failing tier,
# a missing record, an open deviation, an uncovered requirement, a pre-release dependency, and the rest of its kinds. Pester 3: Invoke-Pester tests/build.
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
$repository = Resolve-Path (Join-Path $root '../..')
Import-Module (Join-Path $root 'build/scripts/Gates.psm1') -Force
Import-Module (Join-Path $root 'build/scripts/Release.psm1') -Force

$script:commit = 'c0ffee0000000000000000000000000000000001'

# A complete release in a folder of its own: a product with its versions and baseline, a ledger where every step passed at the commit, the suites'
# evidence, and a copy of the plan whose STATUS has every package done, every milestone reached, every deviation and open item closed.
function New-ReleaseFixture {
    $base = Join-Path ([System.IO.Path]::GetTempPath()) ("prism-studio-release-" + [guid]::NewGuid().ToString('N'))
    $product = New-Item -ItemType Directory -Force (Join-Path $base 'product')
    Set-Content (Join-Path $product 'Directory.Build.props') @'
<Project>
  <PropertyGroup>
    <Version>1.0.0</Version>
    <PrismComponentsSource Condition="'$(PrismComponentsSource)' == ''">released</PrismComponentsSource>
    <PrismStudioPackages>;Prism.Studio.Abstractions;</PrismStudioPackages>
  </PropertyGroup>
</Project>
'@
    $project = New-Item -ItemType Directory -Force (Join-Path $product 'src/Abstractions/Prism.Studio.Abstractions')
    Set-Content (Join-Path $project 'Prism.Studio.Abstractions.csproj') '<Project Sdk="Microsoft.NET.Sdk" />'
    Set-Content (Join-Path $project 'PublicAPI.Shipped.txt') "#nullable enable`nPrism.Studio.AppId"
    Set-Content (Join-Path $project 'PublicAPI.Unshipped.txt') '#nullable enable'
    New-Item -ItemType Directory -Force (Join-Path $product 'openapi'), (Join-Path $product 'src/Web'), (Join-Path $product 'build'), (Join-Path $product 'tests/Suites') | Out-Null
    Set-Content (Join-Path $product 'openapi/v1.0.0.json') '{ "openapi": "3.1.2", "paths": {} }'
    Set-Content (Join-Path $product 'src/Web/package.json') '{ "name": "prism-studio-web", "version": "1.0.0" }'
    Set-Content (Join-Path $product 'build/prerelease.allow.txt') 'PrismAI.Gateway*'
    Set-Content (Join-Path $product 'tests/Suites/ChaosSuite.cs') 'RequirementEvidence.Write("STU-REL-1", nameof(ChaosSuite), evidence);'

    $ledger = New-Item -ItemType Directory -Force (Join-Path $base 'ledger')
    foreach ($step in Get-ReleaseSteps) {
        @{ target = $step.Target; passed = $true; commit = $script:commit; clean = $true; seconds = 10 } | ConvertTo-Json | Set-Content (Join-Path $ledger "$($step.Target).json")
    }
    $records = New-Item -ItemType Directory -Force (Join-Path $base 'records')
    @{ requirement = 'STU-REL-1'; suite = 'ChaosSuite'; referenceEnvironment = $true; machine = 'reference'; evidence = @{ minutes = 60 } } | ConvertTo-Json |
        Set-Content (Join-Path $records 'STU-REL-1.ChaosSuite.json')

    $design = New-Item -ItemType Directory -Force (Join-Path $base 'design')
    New-Item -ItemType Directory -Force (Join-Path $design 'product') | Out-Null
    Copy-Item (Join-Path $repository 'design/Prism-Studio/product/requirements') (Join-Path $design 'product') -Recurse
    New-Item -ItemType Directory -Force (Join-Path $design 'implementation/records') | Out-Null
    Get-ChildItem (Join-Path $repository 'design/Prism-Studio/implementation') -File | Copy-Item -Destination (Join-Path $design 'implementation')
    $status = Join-Path $design 'implementation/STATUS.md'
    $text = (Get-Content $status -Raw) -replace "`r`n", "`n"
    $text = [regex]::Replace($text, '(?m)^(\| T\d+\.\d+ \| [^|]+ \| [SML] \| [^|]* \| )[^|]+( \|)', '${1}Done$2')
    $text = [regex]::Replace($text, '(?m)^(\| [^|]+ \| T\d+[^|]* \| )(Not reached|Reached[^|]*)( \|)$', '${1}Reached (the fixture)$3')
    $five = $text.IndexOf('## 5. Deviations'); $six = $text.IndexOf('## 6. Open items')
    $text = $text.Substring(0, $five) + @"
## 5. Deviations

| Date | Work package | What differs from the plan or the design | Corrected in |
|---|---|---|---|
| 2026-12-24 | T0.1 | Something that differed | Design 01, section 2 |

## 6. Open items

| Item | Found by | Owner | State |
|---|---|---|---|
| Something found | T1.1 | T1.2 | Done: 0000000 |

"@
    Set-Content $status $text -NoNewline
    Set-Content (Join-Path $design 'implementation/records/t12.5-requirement-suites.md') @'
# T12.5

## The requirements

| Requirement | Suite | Verified by | Measured | State |
|---|---|---|---|---|
| STU-REL-1 | `ChaosSuite` | Chaos test | An hour, nothing lost | Met |
'@
    $rows = 1..6 | ForEach-Object { "| $_ | The criterion | records/t12.5-requirement-suites.md; 0000000 | Met | — |" }
    Set-Content (Join-Path $design 'implementation/records/release-1.0.md') (@('# Release 1.0', '', '## The release criteria', '', '| Criterion | What it asks | Evidence | State | Waits for |', '|---|---|---|---|---|') + $rows)

    [pscustomobject]@{ Base = $base; Product = $product.FullName; Ledger = $ledger.FullName; Records = $records.FullName; Design = $design.FullName; Status = $status }
}

function Get-FixtureGaps($Fixture, [hashtable] $With = @{}) {
    $arguments = @{
        Root = $Fixture.Product; Design = $Fixture.Design; Tool = (Join-Path $repository 'tools/prism-studio-plan.py'); Ledger = $Fixture.Ledger
        Records = $Fixture.Records; Commit = $script:commit; Clean = $true; Packages = @([pscustomobject]@{ Id = 'Npgsql'; Version = '11.0.0' })
        SigningKeys = [pscustomobject]@{ Packages = $true; Images = $true }; Quick = $true
    }
    foreach ($key in $With.Keys) { $arguments[$key] = $With[$key] }
    @(Get-ReleaseGaps @arguments)
}

function Edit-File([string] $Path, [string] $Pattern, [string] $Replacement) {
    $text = (Get-Content $Path -Raw) -replace "`r`n", "`n"
    if ($text -notmatch $Pattern) { throw "The fixture has no '$Pattern' in $Path." }
    Set-Content $Path ([regex]::Replace($text, $Pattern, $Replacement)) -NoNewline
}

Describe 'ReleaseCheckTests' {
    It 'finds no gap in a complete release' {
        $fixture = New-ReleaseFixture
        try { (Get-FixtureGaps $fixture | ForEach-Object { "$($_.Kind) $($_.Item): $($_.Detail)" }) -join "`n" | Should BeNullOrEmpty }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a failing tier: the step run fails' {
        $fixture = New-ReleaseFixture
        try {
            Remove-Item (Join-Path $fixture.Ledger 'test-e2e.json')
            $gaps = Get-FixtureGaps $fixture @{ Quick = $false; Runner = { param($step) $step -ne 'test-e2e' } }
            $gaps.Count | Should Be 1
            $gaps[0].Kind | Should Be 'Step'
            $gaps[0].Item | Should Be 'test-e2e'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a failing tier: the ledger shows it failed, or passed at another commit, and -Quick runs nothing' {
        $fixture = New-ReleaseFixture
        try {
            @{ target = 'test-security'; passed = $false; commit = $script:commit; clean = $true } | ConvertTo-Json | Set-Content (Join-Path $fixture.Ledger 'test-security.json')
            @{ target = 'test-component'; passed = $true; commit = 'another'; clean = $true } | ConvertTo-Json | Set-Content (Join-Path $fixture.Ledger 'test-component.json')
            $ran = [System.Collections.Generic.List[string]]::new()
            $gaps = Get-FixtureGaps $fixture @{ Runner = { param($step) $ran.Add($step); $true }.GetNewClosure() }
            ($gaps | ForEach-Object Item | Sort-Object) -join ',' | Should Be 'test-component,test-security'
            $ran.Count | Should Be 0
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a target that has not arrived, and for a unit tier over five minutes' {
        $fixture = New-ReleaseFixture
        try {
            Remove-Item (Join-Path $fixture.Ledger 'mutation.json')
            @{ target = 'test-unit'; passed = $true; commit = $script:commit; clean = $true; seconds = 301 } | ConvertTo-Json | Set-Content (Join-Path $fixture.Ledger 'test-unit.json')
            $gaps = Get-FixtureGaps $fixture @{ NotReady = @('mutation') }
            ($gaps | ForEach-Object Item | Sort-Object) -join ',' | Should Be 'mutation,test-unit'
            ($gaps | Where-Object Item -eq 'mutation').Detail | Should Match 'has not arrived'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a missing record: the evidence of a suite' {
        $fixture = New-ReleaseFixture
        try {
            Remove-Item (Join-Path $fixture.Records 'STU-REL-1.ChaosSuite.json')
            $gaps = Get-FixtureGaps $fixture
            $gaps.Count | Should Be 1
            $gaps[0].Kind | Should Be 'Evidence'
            $gaps[0].Item | Should Be 'STU-REL-1'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for evidence short of the release: ChaosSuite for less than an hour' {
        $fixture = New-ReleaseFixture
        try {
            Edit-File (Join-Path $fixture.Records 'STU-REL-1.ChaosSuite.json') '"minutes": 60' '"minutes": 5'
            $gaps = Get-FixtureGaps $fixture
            $gaps.Count | Should Be 1
            $gaps[0].Detail | Should Match 'ran 5 minutes'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a missing record: a requirement not met, and a release criterion without its row' {
        $fixture = New-ReleaseFixture
        try {
            Edit-File (Join-Path $fixture.Design 'implementation/records/t12.5-requirement-suites.md') '\| Met \|' '| Not met |'
            Edit-File (Join-Path $fixture.Design 'implementation/records/release-1.0.md') '(?m)^\| 6 \|.*\n?' ''
            $gaps = Get-FixtureGaps $fixture
            ($gaps | ForEach-Object { "$($_.Kind) $($_.Item)" } | Sort-Object) -join ',' | Should Be 'Record criterion 6,Record STU-REL-1'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for an open deviation, and passes one the owner accepted' {
        $fixture = New-ReleaseFixture
        try {
            Edit-File $fixture.Status '\| Design 01, section 2 \|' '| L11, section 6, when the design is next revised |'
            $gaps = Get-FixtureGaps $fixture
            $gaps.Count | Should Be 1
            $gaps[0].Kind | Should Be 'Deviation'
            Edit-File $fixture.Status 'when the design is next revised \|' 'when the design is next revised; Accepted by the owner on 2027-01-04 |'
            (Get-FixtureGaps $fixture).Count | Should Be 0
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for an open item, and for a work package that is not done' {
        $fixture = New-ReleaseFixture
        try {
            Edit-File $fixture.Status '\| Done: 0000000 \|' '| Open |'
            Edit-File $fixture.Status '(?m)^(\| T10\.6 \| [^|]+ \| [SML] \| [^|]* \| )Done' '${1}Not started'
            $gaps = Get-FixtureGaps $fixture
            ($gaps | ForEach-Object { "$($_.Kind) $($_.Item)" } | Sort-Object) -join ',' | Should Be 'OpenItem T1.2,Status T10.6'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for an uncovered requirement' {
        $fixture = New-ReleaseFixture
        try {
            Edit-File (Join-Path $fixture.Design 'product/requirements/system-requirements.md') '(?m)^(\| STU-PLT-1 \|.*\n)' "`${1}| STU-PLT-99 | A requirement no work package names | Must |`n"
            $gaps = Get-FixtureGaps $fixture
            $gaps.Count | Should Be 1
            $gaps[0].Kind | Should Be 'Matrix'
            $gaps[0].Detail | Should Match 'STU-PLT-99 has no work package'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a pre-release dependency outside the short list' {
        $fixture = New-ReleaseFixture
        try {
            $packages = @([pscustomobject]@{ Id = 'Some.Preview'; Version = '2.0.0-beta.1' }, [pscustomobject]@{ Id = 'PrismAI.Gateway.Abstractions'; Version = '1.0.0-rc.1' })
            $gaps = Get-FixtureGaps $fixture @{ Packages = $packages }
            $gaps.Count | Should Be 1
            $gaps[0].Kind | Should Be 'Prerelease'
            $gaps[0].Item | Should Be 'Some.Preview'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a version that is not the release, the local feeds, an unshipped public API, a missing frozen description and no signing key' {
        $fixture = New-ReleaseFixture
        try {
            Edit-File (Join-Path $fixture.Product 'Directory.Build.props') '<Version>1.0.0</Version>' '<Version>1.0.0-rc.1</Version>'
            Edit-File (Join-Path $fixture.Product 'Directory.Build.props') '>released<' '>local<'
            Add-Content (Join-Path $fixture.Product 'src/Abstractions/Prism.Studio.Abstractions/PublicAPI.Unshipped.txt') 'Prism.Studio.NewThing'
            Remove-Item (Join-Path $fixture.Product 'openapi/v1.0.0.json')
            $gaps = Get-FixtureGaps $fixture @{ SigningKeys = [pscustomobject]@{ Packages = $false; Images = $true } }
            ($gaps | ForEach-Object { "$($_.Kind) $($_.Item)" } | Sort-Object) -join ',' |
                Should Be 'Api openapi/v1.0.0.json,Api Prism.Studio.Abstractions,Components PrismComponentsSource,Signing packages,Version Directory.Build.props'
        }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }

    It 'fails for a tree with uncommitted changes' {
        $fixture = New-ReleaseFixture
        try { (Get-FixtureGaps $fixture @{ Clean = $false } | ForEach-Object Kind) | Should Be 'Tree' }
        finally { Remove-Item $fixture.Base -Recurse -Force }
    }
}

Describe 'the ledger' {
    It 'records a target with the commit and whether the tree was clean' {
        $folder = Join-Path ([System.IO.Path]::GetTempPath()) ("prism-studio-ledger-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory $folder | Out-Null
        try {
            Write-LedgerEntry -Root $folder -Target 'arch' -Passed $true -Seconds 12.34
            $entry = Get-Content (Join-Path $folder 'TestResults/ledger/arch.json') -Raw | ConvertFrom-Json
            $entry.passed | Should Be $true
            $entry.seconds | Should Be 12.3
        }
        finally { Remove-Item $folder -Recurse -Force }
    }
}

Describe 'the software bill of materials' {
    It 'lists the NuGet and npm components with their licences, the same for the same input' {
        $nuget = @([pscustomobject]@{ Id = 'Npgsql'; Version = '11.0.0'; Licence = 'PostgreSQL' })
        $npm = @([pscustomobject]@{ Id = '@fluentui/react-components'; Version = '9.0.0'; Licence = 'MIT' })
        $time = [DateTimeOffset]::FromUnixTimeSeconds(1767000000)
        $first = New-Sbom -Version '1.0.0' -NuGet $nuget -Npm $npm -Revision 'abc' -Time $time
        $second = New-Sbom -Version '1.0.0' -NuGet $nuget -Npm $npm -Revision 'abc' -Time $time
        $first | Should Be $second
        $bom = $first | ConvertFrom-Json
        $bom.bomFormat | Should Be 'CycloneDX'
        $bom.metadata.component.version | Should Be '1.0.0'
        ($bom.components | ForEach-Object purl) -join ',' | Should Be 'pkg:nuget/Npgsql@11.0.0,pkg:npm/%40fluentui/react-components@9.0.0'
        $bom.serialNumber | Should Match '^urn:uuid:'
    }
}

Describe 'the reproducible packages' {
    It 'gives two packs of the same content the same bytes, whatever time each was made' {
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $folder = Join-Path ([System.IO.Path]::GetTempPath()) ("prism-studio-pack-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force (Join-Path $folder 'a'), (Join-Path $folder 'b') | Out-Null
        try {
            foreach ($side in 'a', 'b') {
                $archive = [System.IO.Compression.ZipFile]::Open((Join-Path $folder "$side/P.1.0.0.nupkg"), [System.IO.Compression.ZipArchiveMode]::Create)
                try {
                    $entry = $archive.CreateEntry('P.nuspec')
                    $entry.LastWriteTime = if ($side -eq 'a') { [DateTimeOffset]::new(2026, 12, 29, 1, 0, 0, [TimeSpan]::Zero) } else { [DateTimeOffset]::new(2026, 12, 29, 2, 30, 4, [TimeSpan]::Zero) }
                    $writer = [System.IO.StreamWriter]::new($entry.Open()); $writer.Write('<package />'); $writer.Dispose()
                }
                finally { $archive.Dispose() }
            }
            $time = [DateTimeOffset]::FromUnixTimeSeconds(1767000000)
            Set-PackageTimes -Folder (Join-Path $folder 'a') -Time $time
            Set-PackageTimes -Folder (Join-Path $folder 'b') -Time $time
            (Get-FileHash (Join-Path $folder 'a/P.1.0.0.nupkg')).Hash | Should Be (Get-FileHash (Join-Path $folder 'b/P.1.0.0.nupkg')).Hash
        }
        finally { Remove-Item $folder -Recurse -Force }
    }
}

Describe 'the signing step' {
    It 'reports every package unsigned without a key, and makes none' {
        $folder = Join-Path ([System.IO.Path]::GetTempPath()) ("prism-studio-sign-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force (Join-Path $folder 'artifacts/packages') | Out-Null
        Set-Content (Join-Path $folder 'artifacts/packages/PrismAI.Studio.Abstractions.1.0.0.nupkg') 'not a real package'
        try {
            Invoke-ReleaseSigning -Root $folder -Images @('prism-studio/prism-studio:1.0.0') -Keys ([pscustomobject]@{ Packages = $false; Images = $false }) | Out-Null
            $lines = Get-Content (Join-Path $folder 'artifacts/signatures.txt')
            $lines[0] | Should Match '^unsigned PrismAI.Studio.Abstractions.1.0.0.nupkg'
            $lines[1] | Should Match '^unsigned prism-studio/prism-studio:1.0.0'
        }
        finally { Remove-Item $folder -Recurse -Force }
    }
}
