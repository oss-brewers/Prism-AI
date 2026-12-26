# Generates the Python client from openapi/v1.json and builds its wheel (WP-9.4, FR-API-031), into
# artifacts/packages/python. The generator is OpenAPI Generator's python generator (Apache-2.0), run from its image pinned
# by digest in build/tools.json, so the machine needs Docker and no Java. It reads OpenAPI 3.0 better than 3.1, so it is
# given the 3.0 copy that build/lib/OpenApi30.psm1 writes. The hand-written stream reader (src/Clients/prismrag-client-python)
# joins the generated package, and the package's README replaces the generated one. Building the wheel needs Python 3.9 or
# later on the PATH (the release pipeline sets it up); pip fetches setuptools for the build. The generated client depends on
# urllib3, pydantic, python-dateutil and typing-extensions: permissive licences, typing-extensions' being the PSF licence of
# Python itself. PRISM_RAG_VERSION names the package's version, Directory.Build.props' VersionPrefix otherwise.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $Context.SolutionRoot 'build/lib/Tools.psm1') -Force
Import-Module (Join-Path $Context.SolutionRoot 'build/lib/OpenApi30.psm1') -Force

$version = if ($env:PRISM_RAG_VERSION) { $env:PRISM_RAG_VERSION -replace '^v', '' } else {
    [regex]::Match([System.IO.File]::ReadAllText((Join-Path $Context.SolutionRoot 'Directory.Build.props')), '<VersionPrefix>([^<]+)</VersionPrefix>').Groups[1].Value
}
$work = Join-Path $Context.ArtifactsRoot 'python'
$source = Join-Path $work 'prismrag-client'
$output = Join-Path $Context.ArtifactsRoot 'packages/python'
foreach ($folder in $work, $output) {
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
}

Write-Step 'Writing the OpenAPI 3.0 copy of the description'
$spec = Join-Path $work 'spec'
New-Item -ItemType Directory -Force -Path $spec | Out-Null
Write-OpenApi30 -Source (Join-Path $Context.SolutionRoot 'openapi/v1.json') -Destination (Join-Path $spec 'v1.json')

Write-Step "Generating the Python client $version"
New-Item -ItemType Directory -Force -Path $source | Out-Null
$image = Get-PinnedImage openapiGenerator (Get-ToolPins $Context.SolutionRoot)
$user = if ($IsLinux -or $IsMacOS) { @('--user', "$(& id -u):$(& id -g)") } else { @() }
Invoke-Tool docker run --rm @user -v "${spec}:/spec:ro" -v "${source}:/out" $image generate `
    --input-spec /spec/v1.json --generator-name python --output /out --package-name prismrag_client `
    --additional-properties "projectName=prismrag-client,packageVersion=$version" --global-property 'apiTests=false,modelTests=false'

$hand = Join-Path $Context.SolutionRoot 'src/Clients/prismrag-client-python'
Copy-Item -LiteralPath (Join-Path $hand 'events.py') -Destination (Join-Path $source 'prismrag_client/events.py') -Force
Copy-Item -LiteralPath (Join-Path $hand 'README.md') -Destination (Join-Path $source 'README.md') -Force
Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $Context.SolutionRoot) 'LICENSE') -Destination (Join-Path $source 'LICENSE') -Force

# The generator's placeholders for the project's metadata, replaced with the project's own.
$pyproject = Join-Path $source 'pyproject.toml'
$text = [System.IO.File]::ReadAllText($pyproject)
$text = $text -replace '(?m)^name = "prismrag_client"', 'name = "prismrag-client"'
$text = $text -replace '(?s)authors = \[.*?\]', 'authors = [{ name = "Prism-RAG contributors" }]'
$text = $text -replace '(?m)^description = .*$', 'description = "The Python client of the Prism-RAG API, generated from its OpenAPI description."'
$text = $text -replace '(?m)^readme = "README.md"', "readme = `"README.md`"`nlicense = `"Apache-2.0`""
$text = $text -replace 'https://github.com/GIT_USER_ID/GIT_REPO_ID', 'https://github.com/oss-brewers/Prism-RAG'
[System.IO.File]::WriteAllText($pyproject, $text)

Write-Step 'Building the wheel'
$python = if (Get-Command python3 -CommandType Application -ErrorAction SilentlyContinue) { 'python3' } else { 'python' }
Invoke-Tool $python -m pip wheel --no-deps --wheel-dir $output $source

Write-Host "Built $(@(Get-ChildItem -LiteralPath $output).Name -join ', ') in $output."
