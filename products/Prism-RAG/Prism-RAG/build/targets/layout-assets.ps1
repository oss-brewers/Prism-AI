# The assets the layout tests and the layout evaluation need, in .layout/ of the solution (WP-5.2): the default model pack,
# installed with `prism-rag admin models install` and verified against its SHA-256s, and the fonts of the generated page set,
# downloaded and checked against tests/fixtures/PrismRag.Fixtures.LayoutGolden/fonts.json. Nothing of it is committed.
#
#   ./build.ps1 layout-assets                  download what is missing (about 320 MB the first time)
#   ./build.ps1 layout-assets -Project <dir>   copy the pack from an offline bundle folder instead of downloading it
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$root = if ($env:PRISM_RAG_LAYOUT_ASSETS) { $env:PRISM_RAG_LAYOUT_ASSETS } else { Join-Path $Context.SolutionRoot '.layout' }
$models = Join-Path $root 'models'
$fonts = Join-Path $root 'fonts'
New-Item -ItemType Directory -Force -Path $models, $fonts | Out-Null

Write-Step "Installing the default model pack in $models"
$cli = Join-Path $Context.SolutionRoot 'src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj'
$arguments = @('run', '--project', $cli, '--configuration', $Context.Configuration, '--', 'admin', 'models', 'install', '--dir', $models)
if ($Context.Project) { $arguments += @('--bundle', (Resolve-Path -LiteralPath $Context.Project).Path) }
Invoke-Tool dotnet @arguments

Write-Step "Fetching the fonts of the page set into $fonts"
$list = [System.IO.File]::ReadAllText((Join-Path $Context.SolutionRoot 'tests/fixtures/PrismRag.Fixtures.LayoutGolden/fonts.json')) | ConvertFrom-Json
foreach ($font in $list) {
    $target = Join-Path $fonts $font.file
    $known = (Test-Path -LiteralPath $target) -and ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $font.sha256.ToUpperInvariant())
    if ($known) { continue }
    $partial = "$target.partial"
    Invoke-WebRequest -Uri $font.source -OutFile $partial -UseBasicParsing
    $hash = (Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash
    if ($hash -ne $font.sha256.ToUpperInvariant()) {
        Remove-Item -LiteralPath $partial
        throw "The font $($font.file) has the SHA-256 $hash, and fonts.json says $($font.sha256)."
    }
    Move-Item -LiteralPath $partial -Destination $target -Force
    Write-Host "Fetched $($font.file)"
}

Write-Host "The layout assets are in $root."
