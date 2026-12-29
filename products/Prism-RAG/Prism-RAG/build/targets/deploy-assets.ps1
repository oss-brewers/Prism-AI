# The deployment assets (WP-9.7; NFR-PORT-005), checked and made ready for a release:
#
#   1. the Compose files of deploy/compose and the Kubernetes manifests of deploy/kubernetes against the options catalogue,
#      the keys the hosts read, built from their code (PrismRag.Deployment.Tests: ComposeFilesTests runs
#      `docker compose config` on every file and profile combination; KubernetesManifestTests); the catalogue is written
#      to artifacts/deploy/options-catalogue.json for operators;
#   2. each overlay of deploy/kubernetes/overlays rendered into artifacts/deploy/kubernetes/<overlay>.yaml with the pinned
#      kubectl's kustomize, and validated against the Kubernetes API's schemas and KEDA's with the pinned kubeconform image;
#   3. the third-party images of the Compose files and of the local overlay resolved to their digests, in
#      artifacts/deploy/images.lock.env, the pins a release ships (implementation document 13, section 2).
#
#   ./build.ps1 deploy-assets
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Tools.psm1') -Force

$pins = Get-ToolPins $Context.SolutionRoot
$output = Join-Path $Context.ArtifactsRoot 'deploy'
New-Item -ItemType Directory -Force -Path (Join-Path $output 'kubernetes') | Out-Null

Write-Step 'Checking the Compose files and the Kubernetes manifests against the options catalogue'
$catalogue = Join-Path $output 'options-catalogue.json'
$env:PRISM_RAG_OPTIONS_CATALOGUE = $catalogue
try {
    Invoke-Tool dotnet test --project (Join-Path $Context.SolutionRoot 'tests/PrismRag.Deployment.Tests/PrismRag.Deployment.Tests.csproj') --configuration $Context.Configuration
}
finally {
    Remove-Item Env:PRISM_RAG_OPTIONS_CATALOGUE -ErrorAction SilentlyContinue
}
Write-Host "The options catalogue: $catalogue"

Write-Step 'Rendering the Kubernetes overlays'
$kubectl = Install-PinnedTool -Name kubectl -SolutionRoot $Context.SolutionRoot -Pins $pins
$rendered = foreach ($overlay in Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'deploy/kubernetes/overlays') -Directory | Sort-Object Name) {
    $file = Join-Path $output "kubernetes/$($overlay.Name).yaml"
    $yaml = & $kubectl kustomize $overlay.FullName
    if ($LASTEXITCODE -ne 0) { throw "kustomize could not render the overlay $($overlay.Name)." }
    [System.IO.File]::WriteAllText($file, ($yaml -join "`n") + "`n")
    Write-Host "  $($overlay.Name): $(@($yaml | Where-Object { $_ -match '^kind:' }).Count) resources in $file"
    $file
}

Write-Step 'Validating them against the schemas of Kubernetes and KEDA'
$kubernetesVersion = ($pins.images.kindNode.image -replace '^[^:]+:v([0-9.]+).*$', '$1')
$schemas = @($pins.schemas.kubeconform | ForEach-Object { '-schema-location'; $_ })
$files = @($rendered | ForEach-Object { "/work/$([System.IO.Path]::GetFileName($_))" })
Invoke-Tool docker run --rm -v "$(Join-Path $output 'kubernetes'):/work:ro" (Get-PinnedImage kubeconform $pins) -strict -summary -kubernetes-version $kubernetesVersion @schemas @files

Write-Step 'Pinning the third-party images by digest'
$images = [ordered]@{}
foreach ($example in Get-ChildItem -LiteralPath (Join-Path $Context.SolutionRoot 'deploy/compose') -Recurse -Force -Filter '.env.example') {
    foreach ($line in [System.IO.File]::ReadAllLines($example.FullName)) {
        if ($line -match '^([A-Z0-9_]+_IMAGE)=(\S+)$') { $images[$Matches[1]] = $Matches[2] }
    }
}
foreach ($line in [System.IO.File]::ReadAllLines((Join-Path $output 'kubernetes/local.yaml'))) {
    if ($line -match '^\s+image:\s*(\S+)$' -and $Matches[1] -notmatch '(^|/)prism-rag(-parser|-migrator|-cli)?(:|@|$)' -and $Matches[1] -notin @($images.Values)) { $images["LOCAL_$($images.Count)"] = $Matches[1] }
}
$lock = foreach ($name in $images.Keys) {
    $image = $images[$name]
    $manifest = (& docker buildx imagetools inspect $image --format '{{json .Manifest}}') -join ''
    if ($LASTEXITCODE -ne 0) { throw "The digest of $image could not be read." }
    $digest = ($manifest | ConvertFrom-Json).digest
    Write-Host "  $image@$digest"
    if ($name -like 'LOCAL_*') { "# deploy/kubernetes/overlays/local: $image@$digest" } else { "$name=$image@$digest" }
}
$lockFile = Join-Path $output 'images.lock.env'
[System.IO.File]::WriteAllText($lockFile, "# The third-party images of this release, pinned by digest (./build.ps1 deploy-assets).`n" + ($lock -join "`n") + "`n")
Write-Host "The digests: $lockFile"
