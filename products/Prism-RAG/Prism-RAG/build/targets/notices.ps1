# Regenerates THIRD-PARTY-NOTICES.md from the lock files and the metadata of the restored packages.
# -Check changes nothing and fails when the committed file is out of date.
#
# NuGet: every package in a packages.lock.json; the licence comes from the package's .nuspec.
# npm:   every package in package-lock.json; the licence is recorded in the lock file.
# A package counts as shipped when a project under src/ resolves it (NuGet) or when it is not a
# development-only dependency (npm). Everything else is used only to build and test.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Step 'Collecting third-party packages'

$root = $Context.SolutionRoot
$output = Join-Path $root 'THIRD-PARTY-NOTICES.md'

# --- NuGet -------------------------------------------------------------------

$globalPackages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }

function Get-NuGetLicence([string]$Id, [string]$Version) {
    $nuspec = Join-Path $globalPackages "$($Id.ToLowerInvariant())/$($Version.ToLowerInvariant())/$($Id.ToLowerInvariant()).nuspec"
    if (-not (Test-Path -LiteralPath $nuspec)) { return 'not restored on this machine' }
    $metadata = ([xml](Get-Content -LiteralPath $nuspec -Raw)).package.metadata
    $licence = $metadata.SelectSingleNode("*[local-name()='license']")
    if ($null -ne $licence) {
        if ($licence.GetAttribute('type') -eq 'expression') { return $licence.InnerText.Trim() }
        return "see $($licence.InnerText.Trim()) in the package"
    }
    $url = $metadata.SelectSingleNode("*[local-name()='licenseUrl']")
    if ($null -ne $url -and $url.InnerText.Trim()) { return $url.InnerText.Trim() }
    return 'not declared'
}

$nuget = @{}
$lockFiles = @(Get-ChildItem -LiteralPath $root -Recurse -Filter 'packages.lock.json' |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|artifacts)[\\/]' })
if ($lockFiles.Count -eq 0) { throw 'No packages.lock.json found. Run ./build.ps1 restore first.' }

foreach ($lockFile in $lockFiles) {
    $relative = [System.IO.Path]::GetRelativePath($root, $lockFile.FullName).Replace('\', '/')
    $shipped = $relative.StartsWith('src/')
    $lock = Get-Content -LiteralPath $lockFile.FullName -Raw | ConvertFrom-Json -AsHashtable
    foreach ($framework in $lock.dependencies.Keys) {
        foreach ($id in $lock.dependencies[$framework].Keys) {
            $entry = $lock.dependencies[$framework][$id]
            if ($entry.type -eq 'Project') { continue }
            $key = "$id $($entry.resolved)"
            if (-not $nuget.ContainsKey($key)) { $nuget[$key] = @{ Id = $id; Version = $entry.resolved; Shipped = $false } }
            if ($shipped) { $nuget[$key].Shipped = $true }
        }
    }
}
foreach ($package in $nuget.Values) { $package.Licence = Get-NuGetLicence $package.Id $package.Version }

# --- npm ---------------------------------------------------------------------

$npm = @{}
$npmLockPath = Join-Path $root 'package-lock.json'
if (Test-Path -LiteralPath $npmLockPath) {
    $npmLock = Get-Content -LiteralPath $npmLockPath -Raw | ConvertFrom-Json -AsHashtable
    foreach ($path in $npmLock.packages.Keys) {
        $marker = 'node_modules/'
        $index = $path.LastIndexOf($marker)
        if ($index -lt 0) { continue }                      # the root package and the workspaces themselves
        $entry = $npmLock.packages[$path]
        if ($entry.ContainsKey('link') -and $entry.link) { continue }   # a workspace linked into node_modules
        $name = $path.Substring($index + $marker.Length)
        $key = "$name $($entry.version)"
        $developmentOnly = $entry.ContainsKey('dev') -and $entry.dev
        $licence = if ($entry.ContainsKey('license') -and $entry.license) { [string]$entry.license } else { 'not declared' }
        if (-not $npm.ContainsKey($key)) { $npm[$key] = @{ Id = $name; Version = $entry.version; Shipped = $false; Licence = $licence } }
        if (-not $developmentOnly) { $npm[$key].Shipped = $true }
    }
}

# --- Markdown ----------------------------------------------------------------

function Format-PackageTable([object[]]$Packages) {
    if ($Packages.Count -eq 0) { return @('None.') }
    $lines = @('| Package | Version | Licence |', '|---|---|---|')
    $sorted = $Packages | Sort-Object -Property { $_.Id.ToLowerInvariant() }, { $_.Version }
    foreach ($package in $sorted) { $lines += "| $($package.Id) | $($package.Version) | $($package.Licence) |" }
    return $lines
}

$nugetShipped = @($nuget.Values | Where-Object { $_.Shipped })
$nugetOther = @($nuget.Values | Where-Object { -not $_.Shipped })
$npmShipped = @($npm.Values | Where-Object { $_.Shipped })
$npmOther = @($npm.Values | Where-Object { -not $_.Shipped })

$lines = @(
    '# Third-Party Notices',
    '',
    'Prism-RAG uses the third-party packages listed below. Each remains under its own licence, which is named here and shipped inside the package.',
    '',
    'This file is generated from the lock files by `./build.ps1 notices`. Do not edit it by hand.',
    '',
    '## Shipped with the product',
    '',
    "### NuGet packages ($($nugetShipped.Count))",
    ''
)
$lines += Format-PackageTable $nugetShipped
$lines += @('', "### npm packages ($($npmShipped.Count))", '')
$lines += Format-PackageTable $npmShipped

# Data files compiled into a plugin rather than restored as a package; this list is kept by hand (WP-5.14).
$lines += @(
    '',
    '### Data compiled into plugins (2)',
    '',
    '| Data | Plugin | Source | Licence |',
    '|---|---|---|---|',
    '| Chinese word dictionary: 349,046 words and their frequencies (`Resources/dictionary.zh.txt.gz`) | `PrismRag.Plugins.Analysis.Cjk` | `dict.txt` of jieba, Copyright (c) Sun Junyi, as distributed in jieba.NET 0.42.2, Copyright (c) Anders Cui | MIT |',
    '| Traditional-to-simplified character table: 3,221 pairs (`Resources/traditional.zh.txt`) | `PrismRag.Plugins.Analysis.Cjk` | `TSCharacters.txt` of OpenCC, Copyright (c) Carbo Kuo (BYVoid) and the OpenCC contributors | Apache-2.0 (https://www.apache.org/licenses/LICENSE-2.0) |',
    '',
    'The MIT licence of the dictionary: Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions: The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.',
    '',
    'The dictionary is the jieba file without its parts of speech. The table is the OpenCC file reduced to single characters that change: each traditional character keeps its first simplified form.'
)
$lines += @('', '## Used only to build and test', '', "### NuGet packages ($($nugetOther.Count))", '')
$lines += Format-PackageTable $nugetOther
$lines += @('', "### npm packages ($($npmOther.Count))", '')
$lines += Format-PackageTable $npmOther

$generated = ($lines -join "`n") + "`n"

Write-Host "NuGet: $($nugetShipped.Count) shipped, $($nugetOther.Count) build and test. npm: $($npmShipped.Count) shipped, $($npmOther.Count) build and test."

if ($Context.Check) {
    $current = if (Test-Path -LiteralPath $output) { ([System.IO.File]::ReadAllText($output)) -replace "`r`n", "`n" } else { '' }
    if (-not [string]::Equals($current, $generated, [System.StringComparison]::Ordinal)) {
        Write-Host 'THIRD-PARTY-NOTICES.md is out of date. Run ./build.ps1 notices and commit the result.'
        exit 1
    }
    Write-Host 'THIRD-PARTY-NOTICES.md is up to date.'
    exit 0
}

[System.IO.File]::WriteAllText($output, $generated, [System.Text.UTF8Encoding]::new($false))
Write-Host 'Wrote THIRD-PARTY-NOTICES.md.'
exit 0
