# Tests of build.ps1 itself (T0.1). Pester 3: Invoke-Pester tests/build.
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')

# A throw-away copy of the product with the Abstractions project only, so that a seeded fault never touches the working tree.
function New-ProductCopy {
    $copy = Join-Path ([System.IO.Path]::GetTempPath()) ("prism-studio-build-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $copy | Out-Null
    foreach ($file in 'build.ps1', 'global.json', 'nuget.config', '.editorconfig', 'Directory.Build.props', 'Directory.Build.targets',
        'Directory.Packages.props', 'BannedSymbols.txt', 'NOTICE') { Copy-Item (Join-Path $root $file) $copy }
    New-Item -ItemType Directory -Path (Join-Path $copy 'build') | Out-Null
    foreach ($item in 'scripts', 'feeds', 'prerelease.allow.txt', 'licences.allow.json', 'coverage-thresholds.json') {
        Copy-Item (Join-Path $root "build/$item") (Join-Path $copy 'build') -Recurse
    }
    New-Item -ItemType Directory -Path (Join-Path $copy 'src/Abstractions') -Force | Out-Null
    Copy-Item (Join-Path $root 'src/Abstractions/Prism.Studio.Abstractions') (Join-Path $copy 'src/Abstractions') -Recurse -Exclude bin, obj
    Get-ChildItem (Join-Path $copy 'src') -Recurse -Directory -Include bin, obj | Remove-Item -Recurse -Force
    Set-Content (Join-Path $copy 'Prism.Studio.slnx') '<Solution><Project Path="src/Abstractions/Prism.Studio.Abstractions/Prism.Studio.Abstractions.csproj" /></Solution>'
    return $copy
}

function Invoke-Build([string] $Folder, [string] $Target) {
    $output = & pwsh -NoProfile -File (Join-Path $Folder 'build.ps1') $Target 2>&1 | Out-String
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
}

Describe 'build.ps1' {
    It 'lists every target with the work package that brings it' {
        $result = Invoke-Build $root 'list'
        $result.Output | Should Match 'test-unit'
        $result.Output | Should Match 'release-check .*\(T12\.7\)'
    }

    It 'says which work package brings a target that has not arrived' {
        $result = Invoke-Build $root 'release-check'
        $result.ExitCode | Should Not Be 0
        $result.Output | Should Match 'arrives with T12\.7'
    }

    It 'refuses an unknown target' {
        $result = Invoke-Build $root 'no-such-target'
        $result.ExitCode | Should Not Be 0
        $result.Output | Should Match "Unknown target 'no-such-target'"
    }
}

Describe 'verify' {
    $copy = New-ProductCopy
    try {
        It 'passes on the clean copy' {
            (Invoke-Build $copy 'verify').ExitCode | Should Be 0
        }

        It 'fails on a seeded formatting fault' {
            $file = Join-Path $copy 'src/Abstractions/Prism.Studio.Abstractions/Seeded.cs'
            Set-Content $file "namespace Prism.Studio;`n/// <summary>Seeded.</summary>`npublic static class Seeded {   public static int Value => 1;   }"
            try { (Invoke-Build $copy 'verify').ExitCode | Should Not Be 0 }
            finally { Remove-Item $file }
        }

        It 'fails on a seeded warning' {
            $file = Join-Path $copy 'src/Abstractions/Prism.Studio.Abstractions/Seeded.cs'
            # CS1591 under GenerateDocumentationFile: a public member without documentation, which warnings-as-errors turns into a failure.
            Set-Content $file "namespace Prism.Studio;`n`npublic static class Seeded`n{`n    public static int Value => 1;`n}"
            try { (Invoke-Build $copy 'verify').ExitCode | Should Not Be 0 }
            finally { Remove-Item $file }
        }
    }
    finally { Remove-Item $copy -Recurse -Force -ErrorAction SilentlyContinue }
}
