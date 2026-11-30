# The container images of the Compose profiles (implementation document 13, section 2): prismrag/api, with the web
# client, prismrag/migrator, and for the Standard profile prismrag/worker and prismrag/cli (WP-5.14), built with the SDK's container support (no Dockerfile) on the chiselled ASP.NET
# runtime that Directory.Build.props pins by digest, and loaded into the local Docker. The apps are published portable,
# so the image's platform takes no runtime-specific restore and the lock files stay as they are.
#
#   ./build.ps1 images                      every image, tagged with the version of the build
#   ./build.ps1 images -Project migrator    one image
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$version = if ($env:PRISMRAG_VERSION) { $env:PRISMRAG_VERSION } else {
    [regex]::Match((Get-Content -Raw -LiteralPath (Join-Path $Context.SolutionRoot 'Directory.Build.props')), '<VersionPrefix>([^<]+)</VersionPrefix>').Groups[1].Value
}
$platform = if ($env:PRISMRAG_IMAGE_PLATFORM) { $env:PRISMRAG_IMAGE_PLATFORM } else { 'linux-x64' }
$images = [ordered]@{
    api      = 'src/Hosts/PrismRag.Api/PrismRag.Api.csproj'
    migrator = 'src/Hosts/PrismRag.Migrator/PrismRag.Migrator.csproj'
    worker   = 'src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj'
    cli      = 'src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj'
}

foreach ($name in $images.Keys) {
    if ($Context.Project -and $Context.Project -ne $name) { continue }
    Write-Step "Building prismrag/${name}:$version ($platform)"
    $arguments = @(
        'publish', (Join-Path $Context.SolutionRoot $images[$name]),
        '--configuration', 'Release',
        '-t:PublishContainer',
        "-p:ContainerRuntimeIdentifier=$platform",
        '-p:UseAppHost=false',
        "-p:ContainerImageTags=$version"
    )
    # A machine that installed the web packages already skips the clean install of the API's web client.
    if ($name -eq 'api' -and (Test-Path -LiteralPath (Join-Path $Context.SolutionRoot 'node_modules'))) { $arguments += '-p:WebClientSkipInstall=true' }
    Invoke-Tool dotnet @arguments
}
