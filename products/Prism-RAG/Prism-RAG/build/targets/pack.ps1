# Packs what the release publishes into artifacts/packages (WP-0.7, WP-9.4):
#
# - the NuGet packages of the projects that set IsPackable: the plugin SDK and the contracts it rests on
#   (PrismAI.RAG.Plugins.Sdk, PrismAI.RAG.Abstractions, PrismAI.RAG.SharedKernel), the test
#   toolkit and the conformance kits, which plugin authors reference, the .NET client (PrismAI.RAG.Client) and the CLI as
#   a .NET tool (PrismAI.RAG.Cli); and the server (PrismAI.RAG.Server) with the engine it depends on, the modules, their
#   contracts and the infrastructure (PrismAI.RAG.<name>), which Directory.Build.props makes packable (C7.3);
# - the CLI as a self-contained single-file binary for each runtime of PRISM_RAG_CLI_RUNTIMES (runtime identifiers
#   separated by commas; this machine's runtime when not set), archived in artifacts/packages/cli;
# - the npm package of the TypeScript client (@prismrag/client) in artifacts/packages/npm, compiled to ES modules with
#   declarations by src/Clients/prismrag-client-ts/scripts/pack.mjs.
#
# PRISM_RAG_VERSION names the version of the npm package and of the binaries' archives; the NuGet packages carry the
# version the build gives them. The release workflow publishes them for a tag. The Python client is generated and built
# by the python-client target.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$output = Join-Path $Context.ArtifactsRoot 'packages'
foreach ($folder in (Join-Path $output 'npm'), (Join-Path $output 'cli')) {
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}

if (Test-Path -LiteralPath $output) {
    Get-ChildItem -LiteralPath $output -Filter *.nupkg | Remove-Item -Force
}

Write-Step 'Packing the NuGet packages'
$packable = @(Get-ChildItem -LiteralPath $Context.SolutionRoot -Recurse -Filter *.csproj |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|artifacts)[\\/]' -and ([IO.File]::ReadAllText($_.FullName) -match '<IsPackable>\s*true\s*</IsPackable>' -or $_.FullName -match '[\\/]src[\\/]Modules[\\/]' -or $_.Name -eq 'PrismRag.Infrastructure.csproj') } |
    Sort-Object FullName)
# The engine's packages take their identifiers (PrismAI.RAG.<name>) only for packing (Directory.Build.props,
# PrismRagPackageIds): NuGet records a project reference by its package identifier, so the solution is restored again with
# them, its lock files written beside the output and not over the committed ones, and restored as committed afterwards.
$packLocks = Join-Path $Context.ArtifactsRoot 'pack-locks'
Invoke-Tool dotnet restore $Context.Solution --nologo -v q '-p:PrismRagPackageIds=true' '-p:RestoreLockedMode=false' "-p:PrismRagLockFileDirectory=$packLocks"
try {
    foreach ($project in $packable) {
        Invoke-Tool dotnet pack $project.FullName --no-restore --nologo -v q --configuration $Context.Configuration --output $output '-p:PrismRagPackageIds=true'
    }
}
finally {
    Invoke-Tool dotnet restore $Context.Solution --nologo -v q
}

$packages = @(Get-ChildItem -LiteralPath $output -Filter *.nupkg | Sort-Object Name)
foreach ($expected in 'PrismAI.RAG.SharedKernel', 'PrismAI.RAG.Abstractions', 'PrismAI.RAG.Plugins.Sdk', 'PrismAI.RAG.Testing', 'PrismAI.RAG.Conformance', 'PrismAI.RAG.Client', 'PrismAI.RAG.Cli', 'PrismAI.RAG.Server', 'PrismAI.RAG.Infrastructure', 'PrismAI.RAG.Knowledge', 'PrismAI.RAG.Knowledge.Contracts') {
    if (-not ($packages | Where-Object { $_.Name -like "$expected.[0-9]*.nupkg" })) {
        throw "The package '$expected' was not produced."
    }
}

Write-Host "Packed $($packages.Count) package(s): $(($packages | ForEach-Object Name) -join ', ')."

Write-Step 'Publishing the CLI as self-contained binaries'
$runtimes = if ($env:PRISM_RAG_CLI_RUNTIMES) { @($env:PRISM_RAG_CLI_RUNTIMES -split '[,\s]+' | Where-Object { $_ }) } else {
    @([System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier)
}
$cli = Join-Path $Context.SolutionRoot 'src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj'
$version = if ($env:PRISM_RAG_VERSION) { $env:PRISM_RAG_VERSION -replace '^v', '' } else {
    [regex]::Match([System.IO.File]::ReadAllText((Join-Path $Context.SolutionRoot 'Directory.Build.props')), '<VersionPrefix>([^<]+)</VersionPrefix>').Groups[1].Value
}
$archives = Join-Path $output 'cli'
New-Item -ItemType Directory -Force -Path $archives | Out-Null
foreach ($runtime in $runtimes) {
    $publish = Join-Path $Context.ArtifactsRoot "cli/$runtime"
    if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }

    # A runtime's restore needs its runtime packs, which the committed lock files of the portable build do not list. It
    # writes lock files of its own beside the output instead (Directory.Build.props, PrismRagLockFileDirectory); the
    # versions still come from Directory.Packages.props.
    Invoke-Tool dotnet publish $cli --nologo -v q --configuration $Context.Configuration --runtime $runtime --self-contained `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=none' '-p:RestoreLockedMode=false' `
        "-p:PrismRagLockFileDirectory=$(Join-Path $Context.ArtifactsRoot "cli/$runtime-locks")" --output $publish

    $name = "prismrag-$version-$runtime"
    if ($runtime -like 'win-*') {
        Compress-Archive -Path (Join-Path $publish '*') -DestinationPath (Join-Path $archives "$name.zip") -Force
    }
    else {
        Invoke-Tool tar -czf (Join-Path $archives "$name.tar.gz") -C $publish .
    }
}

Write-Host "Published the CLI for $($runtimes -join ', ') into $archives."

Write-Step 'Packing the npm package of the TypeScript client'
Invoke-Tool node (Join-Path $Context.SolutionRoot 'src/Clients/prismrag-client-ts/scripts/pack.mjs') --version $version --out (Join-Path $output 'npm')
