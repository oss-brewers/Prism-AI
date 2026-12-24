#requires -Version 7
<#
.SYNOPSIS
    Builds the harness, generates the page set and measures every pack, on this machine and, with -Linux,
    in a Linux container limited to the reference worker of the non-functional requirements (8 processors,
    16 GiB). Results go to results/ as one JSON file per run.

.EXAMPLE
    ./fetch-assets.ps1; ./measure.ps1; ./measure.ps1 -Linux
#>
[CmdletBinding()]
param(
    [switch] $Linux,
    # The container platform: linux/amd64, or linux/arm64 where the machine can run it.
    [string] $Platform = 'linux/amd64',
    [string[]] $Packs = @('a-large', 'b-compact', 'c-balanced', 'd-balanced-sequence'),
    [int] $Threads = 8,
    [switch] $SkipVariants
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$image = 'mcr.microsoft.com/dotnet/runtime:10.0'
$suffix = if ($Linux) { $Platform.Replace('/', '-').Replace('amd64', 'x64') } else { 'windows-x64' }

function Invoke-Spike {
    param([string[]] $Arguments)
    if ($Linux) {
        # Forward slashes: the arguments are read inside the container.
        $inside = $Arguments | ForEach-Object { $_.Replace('\', '/') }
        docker run --rm --platform $Platform --cpus 8 --memory 16g -v "${PSScriptRoot}:/spike" -w /spike $image dotnet bin/Release/net10.0/layout-spike.dll @inside
    }
    else {
        dotnet bin/Release/net10.0/layout-spike.dll @Arguments
    }
    if ($LASTEXITCODE -ne 0) { Write-Host "exit code $LASTEXITCODE for: $($Arguments -join ' ')" }
}

if (-not $Linux) {
    dotnet build LayoutSpike.csproj -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The harness does not build.' }
    Invoke-Spike @('generate', '--out', '.work/golden', '--fonts', '.assets/fonts')
}

New-Item -ItemType Directory -Force results | Out-Null
$common = @('--models', '.assets/models', '--set', '.work/golden', '--threads', "$Threads")
# On this machine the process is held to the first eight logical processors; the container has its own limit.
if (-not $Linux) { $common += @('--processors', '8') }
foreach ($pack in $Packs) {
    Invoke-Spike (@('run', '--pack', "packs/$pack.json", '--out', "results/$pack-$suffix.json") + $common)
}

if (-not $SkipVariants) {
    # The table models on their own: the table regions are given, so the layout model plays no part.
    foreach ($pack in @('c-balanced', 'd-balanced-sequence') | Where-Object { $_ -in $Packs }) {
        Invoke-Spike (@('run', '--pack', "packs/$pack.json", '--given-tables', '--out', "results/$pack-given-tables-$suffix.json") + $common)
    }

    if ('c-balanced' -in $Packs) {
        # Reading order without the column rules, and the cost of the runtime's memory arena.
        Invoke-Spike (@('run', '--pack', 'packs/c-balanced.json', '--no-columns', '--out', "results/c-balanced-no-columns-$suffix.json") + $common)
        Invoke-Spike (@('run', '--pack', 'packs/c-balanced.json', '--no-arena', '--out', "results/c-balanced-no-arena-$suffix.json") + $common)
        Invoke-Spike (@('run', '--pack', 'packs/c-balanced.json', '--threads', '4', '--processors', '4', '--models', '.assets/models', '--set', '.work/golden', '--out', "results/c-balanced-4-threads-$suffix.json"))
    }

    # Region detection on real pages with labelled regions, where they have been fetched (fetch-real-pages.ps1).
    if (-not $Linux -and (Test-Path '.work/real/truth.json')) {
        foreach ($pack in @('b-compact', 'c-balanced') | Where-Object { $_ -in $Packs }) {
            Invoke-Spike @('run', '--pack', "packs/$pack.json", '--models', '.assets/models', '--set', '.work/real', '--merge-truth-lists', '--threads', "$Threads", '--processors', '8', '--out', "results/$pack-real-pages-$suffix.json")
        }
    }

    Invoke-Spike @('trial', '--pack', 'packs/c-balanced.json', '--models', '.assets/models', '--set', '.work/golden', '--out', "results/trial-$suffix.json")
}
