# The default sandbox image's build, scan and lock (WP-6.7; design 10, section 10; images/sandbox/packages.md), for build.ps1's targets
# sandbox-image and sandbox-image-scan. The image is built with BuildKit into the machine's image store and pushed nowhere.

Set-StrictMode -Version Latest

# The scanner, pinned by digest; its database is kept in a volume of its own between scans.
$script:Trivy = 'aquasec/trivy:0.69.1@sha256:1c78ed1ef824ab8bb05b04359d186e4c1229d0b3e67005faacb54a7d71974f73'
$script:Repository = 'prism-agents/sandbox'

function Get-SandboxImageFolder([string] $Root) { Join-Path $Root 'images/sandbox' }

# This machine's architecture as an image platform names it: amd64 or arm64.
function Get-NativeArchitecture { [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64' ? 'arm64' : 'amd64' }

# The lock of the image: what the last build recorded, or the defaults of a first build (the time of the image's inputs).
function Read-SandboxImageLock([string] $Root) {
    $path = Join-Path (Get-SandboxImageFolder $Root) 'image.lock.json'
    if (Test-Path $path) { return Get-Content $path -Raw | ConvertFrom-Json -AsHashtable }
    return @{ sourceDateEpoch = 1798070400; platforms = @{} }
}

# The bases the Dockerfile pins, by their build arguments.
function Get-SandboxImageBases([string] $Root) {
    $bases = [ordered]@{}
    foreach ($line in Get-Content (Join-Path (Get-SandboxImageFolder $Root) 'Dockerfile')) {
        if ($line -match '^ARG (PYTHON|NODE|RUNTIME)_IMAGE=(\S+)$') { $bases[$Matches[1].ToLowerInvariant()] = $Matches[2] }
    }
    return $bases
}

# Builds the image for one platform, and returns its digest: the digest of the platform's manifest, by which it is run.
function Invoke-SandboxImageBuild {
    param([string] $Root, [string] $Platform, [long] $Epoch, [string] $Tag, [switch] $NoCache)
    $folder = Get-SandboxImageFolder $Root
    $metadata = New-TemporaryFile
    try {
        $arguments = @('buildx', 'build', '--platform', $Platform, '--build-arg', "SOURCE_DATE_EPOCH=$Epoch", '--provenance=false', '--sbom=false',
            '--metadata-file', $metadata.FullName, '--output', "type=image,name=$($script:Repository):$Tag,rewrite-timestamp=true,unpack=false")
        if ($NoCache) { $arguments += '--no-cache' }
        & docker @arguments $folder | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "The sandbox image did not build for $Platform." }
        $digest = (Get-Content $metadata.FullName -Raw | ConvertFrom-Json).'containerimage.digest'
        if ($digest -notmatch '^sha256:[0-9a-f]{64}$') { throw "The build of $Platform reported no digest." }
        return $digest
    }
    finally { Remove-Item $metadata.FullName -ErrorAction SilentlyContinue }
}

# What a built image holds, read by its own interpreters: Python's and Node's versions and the installed distributions.
function Get-SandboxImageContents([string] $Reference) {
    $python = & docker run --rm --network none --read-only $Reference python -I -c "import json, sys, importlib.metadata as m; print(json.dumps({'python': sys.version.split()[0], 'libraries': sorted(((d.metadata['Name'].lower(), d.version) for d in m.distributions()))}))"
    if ($LASTEXITCODE -ne 0) { throw "The image $Reference does not run Python." }
    $node = & docker run --rm --network none --read-only $Reference node -e "console.log(process.version.slice(1))"
    if ($LASTEXITCODE -ne 0) { throw "The image $Reference does not run Node.js." }
    $read = $python | ConvertFrom-Json
    return [ordered]@{ python = $read.python; node = "$node".Trim(); libraries = @($read.libraries | ForEach-Object { [ordered]@{ name = $_[0]; version = $_[1] } }) }
}

# Builds the image for each platform, checks that a second build without the cache gives the same digest when asked, and writes the lock.
function Invoke-SandboxImage {
    param([string] $Root, [string[]] $Platforms = @('linux/amd64'), [switch] $Verify)
    $lock = Read-SandboxImageLock $Root
    $epoch = [long]$lock.sourceDateEpoch
    $built = [ordered]@{}
    # One image for each platform, so that each has the digest it is run by; a list may come as one argument, separated by commas.
    $Platforms = @($Platforms | ForEach-Object { $_.Split(',', [StringSplitOptions]::RemoveEmptyEntries -bor [StringSplitOptions]::TrimEntries) } | Select-Object -Unique)
    foreach ($platform in $Platforms) {
        $architecture = $platform.Split('/')[-1]
        $digest = Invoke-SandboxImageBuild -Root $Root -Platform $platform -Epoch $epoch -Tag "dev-$architecture"
        if ($Verify) {
            $again = Invoke-SandboxImageBuild -Root $Root -Platform $platform -Epoch $epoch -Tag "verify-$architecture" -NoCache
            if ($again -ne $digest) { throw "The sandbox image is not reproducible for ${platform}: $digest, then $again." }
            Write-Host "Reproducible for ${platform}: two builds, one without the cache, give $digest." -ForegroundColor Green
        }
        $built[$platform] = [ordered]@{ digest = $digest; reference = "$($script:Repository)@$digest" }
    }

    $native = $built.Keys | Where-Object { $_ -eq "linux/$(Get-NativeArchitecture)" } | Select-Object -First 1
    $contents = Get-SandboxImageContents $built[($native ?? @($built.Keys)[0])].reference
    $recorded = [ordered]@{}
    foreach ($key in @($lock.platforms.Keys) + @($built.Keys) | Sort-Object -Unique) { $recorded[$key] = $built.Contains($key) ? $built[$key] : $lock.platforms[$key] }
    $record = [ordered]@{
        comment = 'Written by build.ps1 sandbox-image (WP-6.7; images/sandbox/packages.md): the digest of the image for each platform it was built for, the pinned bases, and what the image holds. A release writes its digest into ContainerSandboxOptions.DefaultPythonImage and DefaultJavaScriptImage.'
        repository = $script:Repository
        sourceDateEpoch = $epoch
        bases = Get-SandboxImageBases $Root
        platforms = $recorded
        python = $contents.python
        node = $contents.node
        libraries = $contents.libraries
    }
    $json = ($record | ConvertTo-Json -Depth 6) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText((Join-Path (Get-SandboxImageFolder $Root) 'image.lock.json'), $json + "`n")
    return $built
}

# The findings the scan accepts, as Trivy's ignore file: the lines of vulnerability-exceptions.txt whose expiry has not passed.
function Get-SandboxScanExceptions([string] $Root, [datetime] $Today) {
    $accepted = @()
    foreach ($line in Get-Content (Join-Path (Get-SandboxImageFolder $Root) 'vulnerability-exceptions.txt')) {
        if ($line -match '^\s*(#|$)') { continue }
        $parts = $line.Split('|') | ForEach-Object Trim
        if ($parts.Count -lt 3 -or -not $parts[2]) { throw "The exception '$line' needs an id, an expiry (yyyy-mm-dd) and a reason." }
        if ([datetime]::ParseExact($parts[1], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture) -ge $Today.Date) { $accepted += $parts[0] }
    }
    return $accepted
}

# Scans the image built for this machine's platform with Trivy, from a saved copy of it, and fails on a finding of high or critical severity
# that no unexpired exception accepts.
function Invoke-SandboxImageScan {
    param([string] $Root)
    $lock = Read-SandboxImageLock $Root
    $native = "linux/$(Get-NativeArchitecture)"
    $ordered = @($lock.platforms.Keys | Sort-Object { $_ -ne $native }, { $_ })
    $reference = $ordered | ForEach-Object { $lock.platforms[$_].reference } | Where-Object { & docker image inspect $_ *> $null; $LASTEXITCODE -eq 0 } | Select-Object -First 1
    if (-not $reference) { throw 'No image of image.lock.json is on this machine: run build.ps1 sandbox-image first.' }
    $work = Join-Path ([System.IO.Path]::GetTempPath()) "prism-agents-scan-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory $work | Out-Null
    try {
        & docker image save -o (Join-Path $work 'image.tar') $reference
        if ($LASTEXITCODE -ne 0) { throw "The image $reference could not be saved for the scan." }
        Set-Content (Join-Path $work '.trivyignore') (Get-SandboxScanExceptions $Root (Get-Date)) -Encoding utf8
        & docker run --rm --label prism.agents.sandbox.scan=1 -v "${work}:/scan:ro" -v 'prism-agents-trivy-cache:/root/.cache/trivy' $script:Trivy `
            image --input /scan/image.tar --scanners vuln --severity HIGH,CRITICAL --ignorefile /scan/.trivyignore --exit-code 3 --timeout 30m --skip-version-check --no-progress
        if ($LASTEXITCODE -eq 3) { throw "The sandbox image $reference has a finding of high or critical severity that no exception accepts (images/sandbox/vulnerability-exceptions.txt)." }
        if ($LASTEXITCODE -ne 0) { throw "The scan of the sandbox image $reference did not run to its end (exit code $LASTEXITCODE)." }
        Write-Host "The sandbox image $reference has no finding of high or critical severity that is not accepted." -ForegroundColor Green
    }
    finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}

Export-ModuleMember -Function Invoke-SandboxImage, Invoke-SandboxImageScan, Get-SandboxScanExceptions, Read-SandboxImageLock
