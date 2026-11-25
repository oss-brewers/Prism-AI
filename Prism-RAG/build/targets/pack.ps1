# Packs the projects that ship as NuGet packages into artifacts/packages: the test toolkit and the
# conformance kits, which plugin authors reference. A project opts in with IsPackable.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$output = Join-Path $Context.ArtifactsRoot 'packages'
if (Test-Path -LiteralPath $output) {
    Get-ChildItem -LiteralPath $output -Filter *.nupkg | Remove-Item -Force
}

Write-Step 'Packing the toolkit packages'
$packable = @(Get-ChildItem -LiteralPath $Context.SolutionRoot -Recurse -Filter *.csproj |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|artifacts)[\\/]' -and [IO.File]::ReadAllText($_.FullName) -match '<IsPackable>\s*true\s*</IsPackable>' } |
    Sort-Object FullName)
foreach ($project in $packable) {
    Invoke-Tool dotnet pack $project.FullName --no-restore --nologo -v q --configuration $Context.Configuration --output $output
}

$packages = @(Get-ChildItem -LiteralPath $output -Filter *.nupkg | Sort-Object Name)
foreach ($expected in 'PrismRag.Testing', 'PrismRag.Conformance') {
    if (-not ($packages | Where-Object { $_.Name -like "$expected.[0-9]*.nupkg" })) {
        throw "The package '$expected' was not produced."
    }
}

Write-Host "Packed $($packages.Count) package(s): $(($packages | ForEach-Object Name) -join ', ')."