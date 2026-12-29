# The container images of the deployments (L11, section 7; C7.3):
#
#   prism-rag            the API host, which takes every background role as well when it is given them (Minimal)
#   prism-rag-parser     the worker host: the background roles, with the parser host and its native libraries
#   prism-rag-migrator   the migrator, run to completion before the hosts start
#   prism-rag-cli        the command-line tool, for the one-off jobs of the layout profile (the model pack)
#
# Built with the SDK's container support (no Dockerfile) on the chiselled ASP.NET runtime that Directory.Build.props pins by
# digest. All run as the non-root user 1654 and are loaded into the local Docker; nothing is pushed anywhere. Each is
# tagged under its own name and under PRISM_RAG_IMAGE_PREFIX (ghcr.io/oss-brewers unless set), the name the Compose
# files and the Kubernetes manifests take, so that the images built here stand in for the published ones. The apps are
# published portable, so the image's platform takes no runtime-specific restore and the lock files stay as they are.
#
#   ./build.ps1 images                          every image, tagged with the version of the build
#   ./build.ps1 images -Project prism-rag-migrator   one image
#
# PRISM_RAG_IMAGE_PLATFORMS lists the platforms to build, separated by commas (linux-x64, linux-arm64; WP-9.7); without it,
# PRISM_RAG_IMAGE_PLATFORM or linux-x64. The first platform's image is tagged <version>, the one the Compose files and the
# Kubernetes manifests take; each platform's image is also tagged <version>-<arch> (amd64, arm64), and a registry joins
# them under one multi-architecture tag when a release is published (WP-9.12). Another platform than the machine's runs
# under the engine's emulation.
#
# For each image and platform, the software bill of materials (SPDX JSON, by the pinned syft image) is written to
# artifacts/images/sbom/<image>-<version>-<arch>.spdx.json, and the pinned trivy image's report of the vulnerabilities in
# the image to artifacts/images/scan/<image>-<version>-<arch>.json. The scanner reads the image saved as an archive, not
# the bill: from a bill it finds no operating system, so it would miss the distribution's packages (D-R1-44). ImageTests
# (E2E) scans each image again and fails on a high or critical finding.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Tools.psm1') -Force

$version = if ($env:PRISM_RAG_VERSION) { $env:PRISM_RAG_VERSION } else {
    [regex]::Match((Get-Content -Raw -LiteralPath (Join-Path $Context.SolutionRoot 'Directory.Build.props')), '<VersionPrefix>([^<]+)</VersionPrefix>').Groups[1].Value
}
$platforms = @(
    $(if ($env:PRISM_RAG_IMAGE_PLATFORMS) { $env:PRISM_RAG_IMAGE_PLATFORMS -split ',' }
      elseif ($env:PRISM_RAG_IMAGE_PLATFORM) { $env:PRISM_RAG_IMAGE_PLATFORM }
      else { 'linux-x64' }) | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($platform in $platforms) {
    if ($platform -notin 'linux-x64', 'linux-arm64') { throw "The image platform '$platform' is not linux-x64 or linux-arm64." }
}

$images = [ordered]@{
    'prism-rag'          = 'src/Hosts/PrismRag.Api/PrismRag.Api.csproj'
    'prism-rag-parser'   = 'src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj'
    'prism-rag-migrator' = 'src/Hosts/PrismRag.Migrator/PrismRag.Migrator.csproj'
    'prism-rag-cli'      = 'src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj'
}
# The registry and namespace of the published images, which the deployment files name.
$prefix = if ($env:PRISM_RAG_IMAGE_PREFIX) { $env:PRISM_RAG_IMAGE_PREFIX.TrimEnd('/') } else { 'ghcr.io/oss-brewers' }
$pins = Get-ToolPins $Context.SolutionRoot
$artifacts = Join-Path $Context.ArtifactsRoot 'images'
foreach ($folder in 'sbom', 'scan') { New-Item -ItemType Directory -Force -Path (Join-Path $artifacts $folder) | Out-Null }

# The tag of a platform's image: <version>-amd64 or <version>-arm64.
function Get-ArchitectureTag([string]$Platform) { return "$version-$(if ($Platform -eq 'linux-arm64') { 'arm64' } else { 'amd64' })" }

# The bill of materials of an image, from the image saved as an archive.
function Write-BillOfMaterials([string]$Name, [string]$Platform) {
    $tag = Get-ArchitectureTag $Platform
    $archive = Join-Path $artifacts "$Name-$tag.tar"
    Write-Step "Writing the bill of materials of ${Name}:$tag"
    Invoke-Tool docker image save --output $archive "${Name}:$tag"
    try {
        Invoke-Tool docker run --rm -e SYFT_CHECK_FOR_APP_UPDATE=false -v "${artifacts}:/work" (Get-PinnedImage syft $pins) "docker-archive:/work/$Name-$tag.tar" --quiet --output "spdx-json=/work/sbom/$Name-$tag.spdx.json"
    }
    catch {
        Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
        throw
    }
}

$built = [System.Collections.Generic.List[string]]::new()
foreach ($platform in $platforms) {
    $tags = @(Get-ArchitectureTag $platform) + $(if ($platform -eq $platforms[0]) { @($version) } else { @() })
    foreach ($name in $images.Keys) {
        if ($Context.Project -and $Context.Project -ne $name) { continue }
        Write-Step "Building ${name}:$($tags -join ', ') ($platform)"
        $arguments = @(
            'publish', (Join-Path $Context.SolutionRoot $images[$name]),
            '--configuration', 'Release',
            '-t:PublishContainer',
            "-p:ContainerRuntimeIdentifier=$platform",
            '-p:UseAppHost=false',
            "-p:ContainerImageTags=$($tags[0])"
        )
        Invoke-Tool dotnet @arguments
        # The SDK takes one tag here (a list would need a semicolon the command line cannot carry); the others are added,
        # and every tag again under the prefix of the published images.
        foreach ($tag in $tags | Select-Object -Skip 1) { Invoke-Tool docker image tag "${name}:$($tags[0])" "${name}:$tag" }
        foreach ($tag in $tags) { Invoke-Tool docker image tag "${name}:$tag" "$prefix/${name}:$tag" }

        Write-BillOfMaterials -Name $name -Platform $platform | Out-Host
        $built.Add("$name-$(Get-ArchitectureTag $platform)")
    }
}

# The vulnerabilities in each image, from its archive, in one run of the scanner: its database is downloaded once,
# inside the container (a database in a folder shared from Windows cannot be written). The archives go afterwards.
# The scanner's own limit of 5 minutes ran out on a loaded machine while it read the api image (D-R1-99).
Write-Step "Scanning $($built.Count) image(s)"
try {
    $scan = @($built | ForEach-Object { "trivy image --quiet --timeout 20m --format json --output /work/scan/$_.json --input /work/$_.tar || exit 1" }) -join '; '
    Invoke-Tool docker run --rm -v "${artifacts}:/work" -e TRIVY_CACHE_DIR=/tmp/trivy --entrypoint sh (Get-PinnedImage trivy $pins) -c $scan
}
finally {
    foreach ($image in $built) { Remove-Item -LiteralPath (Join-Path $artifacts "$image.tar") -Force -ErrorAction SilentlyContinue }
}
Write-Host "Bills of materials in $(Join-Path $artifacts 'sbom'); scan reports in $(Join-Path $artifacts 'scan')."
