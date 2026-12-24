# The images of Prism-Agents (WP-6.7, WP-6.6, WP-9.6; design 10, sections 9 and 10): the default sandbox image (images/sandbox) and the executor
# service's image (images/executor). Each is built with BuildKit, reproducibly (bases pinned by digest, SOURCE_DATE_EPOCH, rewritten timestamps),
# into this machine's image store for each platform, its digests recorded in its folder's image.lock.json; scanned with Trivy pinned by digest
# against the exceptions of its folder; and, for a release, exported as one multi-platform OCI archive whose index digest is what is published,
# with a CycloneDX bill of materials. Nothing here pushes an image: build.ps1 publish-images does that, from the publish job only.
# build.ps1 imports this module (the targets sandbox-image, executor-image, their scans, release-images, sandbox-image-defaults, publish-images);
# build/tests/Images.Tests.ps1 tests what does not need an engine (Pester 3).

Set-StrictMode -Version Latest

# The scanner, pinned by digest; its database is kept in a volume of its own between scans.
$script:Trivy = 'aquasec/trivy:0.69.1@sha256:1c78ed1ef824ab8bb05b04359d186e4c1229d0b3e67005faacb54a7d71974f73'
# The platforms a release publishes each image for (NFR-PRT-1: Linux x64 and arm64).
$script:ReleasePlatforms = @('linux/amd64', 'linux/arm64')
$script:Definitions = [ordered]@{
    # The sandbox image's inputs are its folder alone, so its digests change only with it, and its lock pins its time.
    sandbox  = @{ Repository = 'prism-agents/sandbox'; Folder = 'images/sandbox'; Context = 'images/sandbox'; Dockerfile = 'images/sandbox/Dockerfile'; Contexts = @{}; Stamped = $false; Published = 'prism-agents-sandbox'; DefaultEpoch = 1798070400; Release = $true }
    # The executor is built from the root of Prism-Agents with the suite's licence from the root of the repository, two folders above; its time is its commit's, and the
    # release stamps the version and the commit into it.
    executor = @{ Repository = 'prism-agents/executor'; Folder = 'images/executor'; Context = '.'; Dockerfile = 'images/executor/Dockerfile'; Contexts = [ordered]@{ suite = '../..' }; Stamped = $true; Published = 'prism-agents-executor'; DefaultEpoch = $null; Release = $true }
    # The reference host's image (WP-8.12; images/host/README.md), built as the executor is, with the operator console. It is the image deploy/
    # runs, not a release artefact of version 1.0, so release-images leaves it out (Get-ReleaseImageNames).
    host     = @{ Repository = 'prism-agents/host'; Folder = 'images/host'; Context = '.'; Dockerfile = 'images/host/Dockerfile'; Contexts = [ordered]@{ suite = '../..' }; Stamped = $true; Published = 'prism-agents-host'; DefaultEpoch = $null; Release = $false }
}

function Get-ImageNames { @($script:Definitions.Keys) }
# The images a release builds, archives and publishes (release-images, publish-images): every image but the reference host's.
function Get-ReleaseImageNames { @($script:Definitions.Keys | Where-Object { $script:Definitions[$_].Release }) }
function Get-ReleasePlatforms { $script:ReleasePlatforms }

function Get-ImageDefinition {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name)
    if (-not $script:Definitions.Contains($Name)) { throw "There is no image '$Name': $((Get-ImageNames) -join ', ')." }
    $d = $script:Definitions[$Name]
    [pscustomobject]@{
        Name = $Name; Repository = $d.Repository; Published = $d.Published; Stamped = $d.Stamped; DefaultEpoch = $d.DefaultEpoch; Release = $d.Release
        Folder = Join-Path $Root $d.Folder; Context = Join-Path $Root $d.Context; Dockerfile = Join-Path $Root $d.Dockerfile
        Contexts = [ordered]@{} + $d.Contexts
        Lock = Join-Path (Join-Path $Root $d.Folder) 'image.lock.json'
        Exceptions = Join-Path (Join-Path $Root $d.Folder) 'vulnerability-exceptions.txt'
    }
}

# This machine's architecture as an image platform names it: amd64 or arm64.
function Get-NativeArchitecture { [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64' ? 'arm64' : 'amd64' }

# A list of platforms, which may come as one argument separated by commas.
function Split-Platforms([string[]] $Platforms) {
    @($Platforms | ForEach-Object { $_.Split(',', [StringSplitOptions]::RemoveEmptyEntries -bor [StringSplitOptions]::TrimEntries) } | Select-Object -Unique)
}

# The lock of an image: what the last build recorded, or nothing yet.
function Read-ImageLock {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    if (Test-Path $definition.Lock) { return Get-Content $definition.Lock -Raw | ConvertFrom-Json -AsHashtable }
    return @{ platforms = @{} }
}

# The bases a Dockerfile pins, by their build arguments ARG <NAME>_IMAGE=<reference>, keyed by the name in lower case.
function Get-ImageBases {
    param([Parameter(Mandatory)] [string] $Dockerfile)
    $bases = [ordered]@{}
    foreach ($line in Get-Content $Dockerfile) {
        if ($line -match '^ARG ([A-Z0-9]+)_IMAGE=(\S+)$') { $bases[$Matches[1].ToLowerInvariant()] = $Matches[2] }
    }
    return $bases
}

# The bases that are not pinned by digest (name[:tag]@sha256:<64 hex>): a release builds only from pinned bases.
function Test-ImageBasesPinned {
    param([Parameter(Mandatory)] [System.Collections.IDictionary] $Bases)
    $problems = @()
    if ($Bases.Count -eq 0) { $problems += 'The Dockerfile names no base as ARG <NAME>_IMAGE=<reference>.' }
    foreach ($key in $Bases.Keys) { if ($Bases[$key] -notmatch '^[^@\s]+@sha256:[0-9a-f]{64}$') { $problems += "The base $key ($($Bases[$key])) is not pinned by digest." } }
    return $problems
}

# The time of an image's build: the lock's for an image whose inputs are its folder; the commit's for one built from the source.
function Get-ImageEpoch {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    if ($definition.DefaultEpoch) {
        $lock = Read-ImageLock -Root $Root -Name $Name
        return [long]($lock.ContainsKey('sourceDateEpoch') ? $lock.sourceDateEpoch : $definition.DefaultEpoch)
    }
    $time = git -C $Root log -1 --format=%ct 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $time) { return [long]315532800 }  # 1980-01-01, outside git
    return [long]$time
}

# The arguments of a build of an image, before the output: the Dockerfile, the named contexts, the time, and for a stamped image the version
# and the commit.
function Get-ImageBuildArguments {
    param([Parameter(Mandatory)] [object] $Definition, [Parameter(Mandatory)] [string] $Platforms, [Parameter(Mandatory)] [long] $Epoch, [string] $Version, [string] $Revision, [switch] $NoCache)
    $arguments = @('buildx', 'build', '--file', $Definition.Dockerfile, '--platform', $Platforms, '--build-arg', "SOURCE_DATE_EPOCH=$Epoch", '--provenance=false', '--sbom=false')
    foreach ($key in $Definition.Contexts.Keys) { $arguments += @('--build-context', "$key=$(Join-Path $Definition.Context $Definition.Contexts[$key])") }
    if ($Definition.Stamped) {
        if ($Version) { $arguments += @('--build-arg', "VERSION=$Version") }
        if ($Revision) { $arguments += @('--build-arg', "SOURCE_REVISION=$Revision") }
    }
    if ($NoCache) { $arguments += '--no-cache' }
    return $arguments
}

# Builds an image for one platform into the machine's image store, and returns its digest: the digest of the platform's manifest, by which
# it is run.
function Invoke-ImageBuild {
    param([string] $Root, [string] $Name, [string] $Platform, [long] $Epoch, [string] $Tag, [string] $Version, [string] $Revision, [switch] $NoCache)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    $metadata = New-TemporaryFile
    try {
        $arguments = (Get-ImageBuildArguments -Definition $definition -Platforms $Platform -Epoch $Epoch -Version $Version -Revision $Revision -NoCache:$NoCache) +
            @('--metadata-file', $metadata.FullName, '--output', "type=image,name=$($definition.Repository):$Tag,rewrite-timestamp=true,unpack=false", $definition.Context)
        & docker @arguments | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "The $Name image did not build for $Platform." }
        $digest = (Get-Content $metadata.FullName -Raw | ConvertFrom-Json).'containerimage.digest'
        if ($digest -notmatch '^sha256:[0-9a-f]{64}$') { throw "The build of the $Name image for $Platform reported no digest." }
        return $digest
    }
    finally { Remove-Item $metadata.FullName -ErrorAction SilentlyContinue }
}

# What a built image holds, read by its own programs: for the sandbox Python's and Node's versions and the installed distributions; for the
# executor the .NET runtimes.
function Get-ImageContents {
    param([Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [string] $Reference)
    if ($Name -eq 'sandbox') {
        $python = & docker run --rm --network none --read-only $Reference python -I -c "import json, sys, importlib.metadata as m; print(json.dumps({'python': sys.version.split()[0], 'libraries': sorted(((d.metadata['Name'].lower(), d.version) for d in m.distributions()))}))"
        if ($LASTEXITCODE -ne 0) { throw "The image $Reference does not run Python." }
        $node = & docker run --rm --network none --read-only $Reference node -e "console.log(process.version.slice(1))"
        if ($LASTEXITCODE -ne 0) { throw "The image $Reference does not run Node.js." }
        $read = $python | ConvertFrom-Json
        return [ordered]@{ python = $read.python; node = "$node".Trim(); libraries = @($read.libraries | ForEach-Object { [ordered]@{ name = $_[0]; version = $_[1] } }) }
    }
    $listing = @(& docker run --rm --network none --read-only --entrypoint dotnet $Reference --list-runtimes)
    if ($LASTEXITCODE -ne 0) { throw "The image $Reference does not run dotnet." }
    $runtimes = [ordered]@{}
    foreach ($line in $listing) { if ($line -match '^(\S+) (\S+) \[') { $runtimes[$Matches[1]] = $Matches[2] } }
    $user = (& docker image inspect $Reference --format '{{.Config.User}}').Trim()
    return [ordered]@{ runtimes = $runtimes; user = $user }
}

# The executor image starts as the deployment runs it (read-only root, every capability dropped, no new privileges, its non-root user) and
# answers its liveness probe; in Development over plain HTTP, since the deployment's certificate is not here. Throws when it does not.
function Test-ExecutorImageRuns {
    param([Parameter(Mandatory)] [string] $Reference, [int] $Seconds = 60)
    $id = (& docker run -d --rm --read-only --cap-drop ALL --security-opt no-new-privileges --tmpfs /tmp --label prism.agents.executor.smoke=1 `
            -e ASPNETCORE_ENVIRONMENT=Development -e ASPNETCORE_URLS=http://+:8080 -p 127.0.0.1::8080 $Reference)
    if ($LASTEXITCODE -ne 0 -or -not $id) { throw "The executor image $Reference did not start." }
    try {
        $port = ((& docker port $id 8080) | Select-Object -First 1) -replace '^.*:', ''
        $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
        while ([DateTime]::UtcNow -lt $deadline) {
            try {
                $live = Invoke-RestMethod -Uri "http://127.0.0.1:$port/healthz/live" -TimeoutSec 5
                if ($live.live -eq $true) { Write-Host "The executor image $Reference runs hardened and answers /healthz/live." -ForegroundColor Green; return }
            }
            catch { Start-Sleep -Milliseconds 500 }
        }
        throw "The executor image $Reference did not answer /healthz/live within $Seconds seconds:`n$((& docker logs $id 2>&1) -join "`n")"
    }
    finally { & docker rm -f $id *> $null }
}

# The reference host's image starts as deploy/ runs it, but alone: in Development, with the offline model and the in-memory stores, a read-only
# root and every capability dropped; it answers /health/live, and serves the operator console under /console/ with its content security policy.
# Throws when it does not.
function Test-HostImageRuns {
    param([Parameter(Mandatory)] [string] $Reference, [int] $Seconds = 90)
    $id = (& docker run -d --rm --read-only --cap-drop ALL --security-opt no-new-privileges --tmpfs /tmp --label prism.agents.host.smoke=1 `
            -e ASPNETCORE_ENVIRONMENT=Development -e Prism__Agents__Host__OfflineModel__Enabled=true -p 127.0.0.1::8080 $Reference)
    if ($LASTEXITCODE -ne 0 -or -not $id) { throw "The host image $Reference did not start." }
    try {
        $port = ((& docker port $id 8080) | Select-Object -First 1) -replace '^.*:', ''
        $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
        while ([DateTime]::UtcNow -lt $deadline) {
            try {
                $live = Invoke-WebRequest -Uri "http://127.0.0.1:$port/health/live" -TimeoutSec 5 -SkipHttpErrorCheck
                if ($live.StatusCode -eq 200) {
                    $console = Invoke-WebRequest -Uri "http://127.0.0.1:$port/console/" -TimeoutSec 5 -SkipHttpErrorCheck
                    if ($console.StatusCode -ne 200 -or "$($console.Headers['Content-Security-Policy'])" -notmatch "default-src 'self'") {
                        throw "The host image $Reference answers /health/live but serves no console under /console/ (status $($console.StatusCode))."
                    }
                    Write-Host "The host image $Reference runs hardened, answers /health/live and serves the console." -ForegroundColor Green
                    return
                }
            }
            catch [System.Net.Http.HttpRequestException] { }
            Start-Sleep -Milliseconds 500
        }
        throw "The host image $Reference did not answer /health/live within $Seconds seconds:`n$((& docker logs $id 2>&1) -join "`n")"
    }
    finally { & docker rm -f $id *> $null }
}

# Builds an image for each platform, checks that a second build without the cache gives the same digest when asked, and writes the lock.
function Invoke-Image {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name, [string[]] $Platforms = @('linux/amd64'), [switch] $Verify, [string] $Version, [string] $Revision)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    $bases = Get-ImageBases -Dockerfile $definition.Dockerfile
    $unpinned = @(Test-ImageBasesPinned -Bases $bases)
    if ($unpinned.Count -gt 0) { throw ("The $Name image cannot be built reproducibly:`n  " + ($unpinned -join "`n  ")) }
    $lock = Read-ImageLock -Root $Root -Name $Name
    $epoch = Get-ImageEpoch -Root $Root -Name $Name
    $built = [ordered]@{}
    foreach ($platform in Split-Platforms $Platforms) {
        $architecture = $platform.Split('/')[-1]
        $digest = Invoke-ImageBuild -Root $Root -Name $Name -Platform $platform -Epoch $epoch -Tag "dev-$architecture" -Version $Version -Revision $Revision
        if ($Verify) {
            $again = Invoke-ImageBuild -Root $Root -Name $Name -Platform $platform -Epoch $epoch -Tag "verify-$architecture" -Version $Version -Revision $Revision -NoCache
            if ($again -ne $digest) { throw "The $Name image is not reproducible for ${platform}: $digest, then $again." }
            Write-Host "Reproducible for ${platform}: two builds, one without the cache, give $digest." -ForegroundColor Green
        }
        $built[$platform] = [ordered]@{ digest = $digest; reference = "$($definition.Repository)@$digest" }
    }

    $native = $built.Keys | Where-Object { $_ -eq "linux/$(Get-NativeArchitecture)" } | Select-Object -First 1
    $reference = $built[($native ?? @($built.Keys)[0])].reference
    $contents = Get-ImageContents -Name $Name -Reference $reference
    if ($Name -eq 'executor') { Test-ExecutorImageRuns -Reference $reference }
    if ($Name -eq 'host') { Test-HostImageRuns -Reference $reference }
    # A platform not built this time keeps its recorded digest only while the inputs that make it are the same: always for the sandbox
    # (its folder), and for the executor only at the same commit, version and bases.
    $sameInputs = $Name -eq 'sandbox' -or ($lock.ContainsKey('revision') -and $lock.revision -eq $Revision -and $lock.ContainsKey('version') -and $lock.version -eq $Version -and
        $lock.ContainsKey('bases') -and (($lock.bases | ConvertTo-Json -Compress) -eq ($bases | ConvertTo-Json -Compress)))
    $recorded = [ordered]@{}
    foreach ($key in @($lock.platforms.Keys) + @($built.Keys) | Sort-Object -Unique) {
        if ($built.Contains($key)) { $recorded[$key] = $built[$key] } elseif ($sameInputs) { $recorded[$key] = $lock.platforms[$key] }
    }
    # The index a release recorded stays only while every platform is still the image it indexes.
    $unchanged = @($built.Keys | Where-Object { $lock.platforms.ContainsKey($_) -and $lock.platforms[$_].digest -eq $built[$_].digest }).Count -eq $built.Count
    $index = if ($sameInputs -and $unchanged -and $lock.ContainsKey('index')) { $lock.index } else { $null }
    Write-ImageLock -Root $Root -Name $Name -Epoch $epoch -Bases $bases -Platforms $recorded -Contents $contents -Version $Version -Revision $Revision -Index $index
    return $built
}

# Writes an image's lock. The sandbox's keeps the shape WP-6.7 gave it (SandboxImageTests reads its platforms and time); the index is the digest
# of the multi-platform index that a release publishes, recorded by release-images.
function Write-ImageLock {
    param([string] $Root, [string] $Name, [long] $Epoch, [System.Collections.IDictionary] $Bases, [System.Collections.IDictionary] $Platforms, [System.Collections.IDictionary] $Contents, [string] $Version, [string] $Revision, [object] $Index)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    $record = [ordered]@{}
    if ($Name -eq 'sandbox') {
        $record.comment = 'Written by build.ps1 sandbox-image (WP-6.7; images/sandbox/packages.md): the digest of the image for each platform it was built for, the pinned bases, and what the image holds. A release writes its digest into ContainerSandboxOptions.DefaultPythonImage and DefaultJavaScriptImage.'
    }
    elseif ($Name -eq 'host') {
        $record.comment = 'Written by build.ps1 host-image (WP-8.12; images/host/README.md): the digest of the reference host''s image for each platform it was built for at the commit and version named here, the pinned bases, and the .NET runtimes it holds. deploy/ runs it; release-images leaves it out.'
    }
    else {
        $record.comment = 'Written by build.ps1 executor-image (WP-6.6, WP-9.6; images/executor/README.md): the digest of the image for each platform it was built for at the commit and version named here, the pinned bases, and the .NET runtimes it holds. The digests change with every commit of the executor''s source; the release records the published ones in build/release/images.json.'
    }
    $record.repository = $definition.Repository
    $record.sourceDateEpoch = $Epoch
    if ($Name -ne 'sandbox') { $record.version = $Version ?? ''; $record.revision = $Revision ?? '' }
    $record.bases = $Bases
    $record.platforms = $Platforms
    if ($Index) { $record.index = $Index }
    foreach ($key in $Contents.Keys) { $record[$key] = $Contents[$key] }
    $json = ($record | ConvertTo-Json -Depth 6) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($definition.Lock, $json + "`n")
}

# The index and the platforms' manifests of a multi-platform OCI archive (the tar of an OCI image layout, as BuildKit's oci exporter writes it):
# index.json names the image index, whose manifests are one per platform. Read with .NET's tar reader, the same on every platform.
function Read-TarEntries {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string[]] $Names)
    $found = @{}
    $stream = [System.IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    try {
        $reader = [System.Formats.Tar.TarReader]::new($stream)
        while ($null -ne ($entry = $reader.GetNextEntry())) {
            $name = $entry.Name -replace '^\./', ''
            if ($name -notin $Names -or -not $entry.DataStream) { continue }
            $text = [System.IO.StreamReader]::new($entry.DataStream)
            $found[$name] = $text.ReadToEnd()
            if ($found.Count -eq $Names.Count) { break }
        }
    }
    finally { $stream.Dispose() }
    return $found
}

function Get-OciArchiveManifests {
    param([Parameter(Mandatory)] [string] $Path)
    $read = {
        param($entry)
        $text = (Read-TarEntries -Path $Path -Names @($entry))[$entry]
        if ($null -eq $text) { throw "$Path has no $entry." }
        $text | ConvertFrom-Json
    }
    $layout = & $read 'index.json'
    $top = @($layout.manifests)
    if ($top.Count -ne 1) { throw "$Path names $($top.Count) images; an archive of a release holds one." }
    $index = $top[0]
    if ($index.mediaType -notin 'application/vnd.oci.image.index.v1+json', 'application/vnd.docker.distribution.manifest.list.v2+json') { throw "$Path holds an image of one platform ($($index.mediaType)), not a multi-platform index." }
    $hex = $index.digest -replace '^sha256:', ''
    $inner = & $read "blobs/sha256/$hex"
    $platforms = [ordered]@{}
    foreach ($m in @($inner.manifests)) {
        if (-not $m.PSObject.Properties['platform']) { continue }
        $key = "$($m.platform.os)/$($m.platform.architecture)$(if ($m.platform.PSObject.Properties['variant'] -and $m.platform.variant) { "/$($m.platform.variant)" })"
        $platforms[$key] = $m.digest
    }
    [pscustomobject]@{ Index = $index.digest; Platforms = $platforms }
}

# Builds an image for every platform of a release as one multi-platform OCI archive, and returns its index digest and its platforms'
# digests; fails when a platform's digest is not the one the image's per-platform build gave (the lock), so the archive is the image that
# was built, verified and scanned. The archive keeps Docker's media types, as the engine's image store writes the per-platform builds: with
# OCI's, the same configuration and layers would have other manifest digests than the lock's.
function Export-ImageArchive {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [string] $Output, [string[]] $Platforms = $script:ReleasePlatforms, [string] $Version, [string] $Revision)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    $platformList = @(Split-Platforms $Platforms)
    $epoch = Get-ImageEpoch -Root $Root -Name $Name
    New-Item -ItemType Directory -Force -Path (Split-Path $Output) | Out-Null
    Remove-Item $Output -Force -ErrorAction SilentlyContinue
    $metadata = New-TemporaryFile
    try {
        $arguments = (Get-ImageBuildArguments -Definition $definition -Platforms ($platformList -join ',') -Epoch $epoch -Version $Version -Revision $Revision) +
            @('--metadata-file', $metadata.FullName, '--output', "type=oci,dest=$Output,rewrite-timestamp=true,oci-mediatypes=false", $definition.Context)
        & docker @arguments | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "The $Name image's archive did not build." }
        $reported = (Get-Content $metadata.FullName -Raw | ConvertFrom-Json).'containerimage.digest'
    }
    finally { Remove-Item $metadata.FullName -ErrorAction SilentlyContinue }
    $read = Get-OciArchiveManifests -Path $Output
    if ($reported -and $reported -ne $read.Index) { throw "The $Name archive's index is $($read.Index), but the build reported $reported." }
    $lock = Read-ImageLock -Root $Root -Name $Name
    $problems = @()
    foreach ($platform in $platformList) {
        if (-not $read.Platforms.Contains($platform)) { $problems += "the archive has no image for $platform"; continue }
        $locked = $lock.platforms.ContainsKey($platform) ? $lock.platforms[$platform].digest : $null
        if ($read.Platforms[$platform] -ne $locked) { $problems += "$platform is $($read.Platforms[$platform]) in the archive and $(if ($locked) { $locked } else { 'not built' }) in image.lock.json" }
    }
    if ($problems.Count -gt 0) { throw ("The $Name archive is not the image that was built and scanned (run build.ps1 $Name-image -Platforms $($platformList -join ',') first):`n  " + ($problems -join "`n  ")) }
    # The index is recorded in the lock, which sandbox-image-defaults reads before the release is tagged.
    $contents = [ordered]@{}
    foreach ($key in @($lock.Keys | Where-Object { $_ -notin 'comment', 'repository', 'sourceDateEpoch', 'version', 'revision', 'bases', 'platforms', 'index' })) { $contents[$key] = $lock[$key] }
    $recorded = [ordered]@{}
    foreach ($key in @($lock.platforms.Keys | Sort-Object)) { $recorded[$key] = $lock.platforms[$key] }
    Write-ImageLock -Root $Root -Name $Name -Epoch $epoch -Bases (Get-ImageBases -Dockerfile $definition.Dockerfile) -Platforms $recorded -Contents $contents `
        -Version ($lock.ContainsKey('version') ? $lock.version : $Version) -Revision ($lock.ContainsKey('revision') ? $lock.revision : $Revision) -Index $read.Index
    [pscustomobject]@{ Name = $Name; Archive = $Output; Index = $read.Index; Platforms = $read.Platforms }
}

# The findings a scan accepts, as Trivy's ignore file: the lines of the image's vulnerability-exceptions.txt whose expiry has not passed.
# One line each: id | yyyy-mm-dd | reason. A folder without the file accepts nothing.
function Get-ImageScanExceptions {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [datetime] $Today)
    if (-not (Test-Path $Path)) { return @() }
    $accepted = @()
    foreach ($line in Get-Content $Path) {
        if ($line -match '^\s*(#|$)') { continue }
        $parts = @($line.Split('|') | ForEach-Object Trim)
        if ($parts.Count -lt 3 -or -not $parts[2]) { throw "The exception '$line' needs an id, an expiry (yyyy-mm-dd) and a reason." }
        if ([datetime]::ParseExact($parts[1], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture) -ge $Today.Date) { $accepted += $parts[0] }
    }
    return $accepted
}

# Scans an image built for this machine's platform (the lock's) with Trivy, from a saved copy of it, and fails on a finding of high or
# critical severity that no unexpired exception accepts. With -Bom, also writes its CycloneDX bill of materials there.
function Invoke-ImageScan {
    param([Parameter(Mandatory)] [string] $Root, [Parameter(Mandatory)] [string] $Name, [string] $Bom)
    $definition = Get-ImageDefinition -Root $Root -Name $Name
    $lock = Read-ImageLock -Root $Root -Name $Name
    $native = "linux/$(Get-NativeArchitecture)"
    $ordered = @($lock.platforms.Keys | Sort-Object { $_ -ne $native }, { $_ })
    $reference = $ordered | ForEach-Object { $lock.platforms[$_].reference } | Where-Object { & docker image inspect $_ *> $null; $LASTEXITCODE -eq 0 } | Select-Object -First 1
    if (-not $reference) { throw "No image of $($Name)'s image.lock.json is on this machine: run build.ps1 $Name-image first." }
    $work = Join-Path ([System.IO.Path]::GetTempPath()) "prism-agents-scan-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory $work | Out-Null
    try {
        & docker image save -o (Join-Path $work 'image.tar') $reference
        if ($LASTEXITCODE -ne 0) { throw "The image $reference could not be saved for the scan." }
        Set-Content (Join-Path $work '.trivyignore') (Get-ImageScanExceptions -Path $definition.Exceptions -Today (Get-Date)) -Encoding utf8
        $trivy = @('run', '--rm', '--label', "prism.agents.$Name.scan=1", '-v', "${work}:/scan", '-v', 'prism-agents-trivy-cache:/root/.cache/trivy', $script:Trivy)
        & docker @trivy image --input /scan/image.tar --scanners vuln --severity HIGH,CRITICAL --ignorefile /scan/.trivyignore --exit-code 3 --timeout 30m --skip-version-check --no-progress
        if ($LASTEXITCODE -eq 3) { throw "The $Name image $reference has a finding of high or critical severity that no exception accepts ($([System.IO.Path]::GetRelativePath($Root, $definition.Exceptions)))." }
        if ($LASTEXITCODE -ne 0) { throw "The scan of the $Name image $reference did not run to its end (exit code $LASTEXITCODE)." }
        Write-Host "The $Name image $reference has no finding of high or critical severity that is not accepted." -ForegroundColor Green
        if ($Bom) {
            & docker @trivy image --input /scan/image.tar --format cyclonedx --output /scan/bom.cdx.json --timeout 30m --skip-version-check --skip-db-update --no-progress --quiet
            if ($LASTEXITCODE -ne 0) { throw "The bill of materials of the $Name image could not be written." }
            New-Item -ItemType Directory -Force -Path (Split-Path $Bom) | Out-Null
            Copy-Item (Join-Path $work 'bom.cdx.json') $Bom -Force
            $components = @((Get-Content $Bom -Raw | ConvertFrom-Json -Depth 64).components).Count
            Write-Host "The bill of materials of the $Name image: $components components, $([System.IO.Path]::GetRelativePath($Root, $Bom))."
        }
        return $reference
    }
    finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}

# ---------------------------------------------------------------- the sandbox image in the provider's defaults (WP-6.7, WP-9.6)

# The default images of the container provider, ContainerSandboxOptions.DefaultPythonImage and DefaultJavaScriptImage, as its source writes them.
function Get-SandboxImageDefaults {
    param([Parameter(Mandatory)] [string] $Path)
    $text = [System.IO.File]::ReadAllText($Path)
    $read = @{}
    foreach ($name in 'DefaultPythonImage', 'DefaultJavaScriptImage') {
        $m = [regex]::Match($text, "public (?:static readonly|const) string $name = ""(?<value>[^""]*)"";")
        if (-not $m.Success) { throw "$Path has no default $name." }
        $read[$name] = $m.Groups['value'].Value
    }
    [pscustomobject]@{ Python = $read.DefaultPythonImage; JavaScript = $read.DefaultJavaScriptImage }
}

# The reference by which a release publishes the sandbox image and names it in the defaults: <registry>/prism-agents-sandbox@<index digest>.
function Get-PublishedImageReference {
    param([Parameter(Mandatory)] [string] $Registry, [Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [string] $Index)
    if ($Index -cnotmatch '^sha256:[0-9a-f]{64}$') { throw "$Index is not an image digest." }
    $Registry = $Registry.TrimEnd('/')
    if ($Registry -cnotmatch '^[a-z0-9][a-z0-9.\-]*(:[0-9]+)?(/[a-z0-9._\-]+)*$') { throw "$Registry is not a registry and namespace, such as ghcr.io/example." }
    "$Registry/$($script:Definitions[$Name].Published)@$Index"
}

# Whether the provider's defaults name the sandbox image of a release: both constants the same reference, ending in the index digest that
# was published (and, given a registry, at that registry). Returns the problems.
function Test-SandboxImageDefaults {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Index, [string] $Registry)
    $defaults = Get-SandboxImageDefaults -Path $Path
    $expected = if ($Registry) { Get-PublishedImageReference -Registry $Registry -Name 'sandbox' -Index $Index } else { $null }
    $problems = @()
    foreach ($pair in @(@('DefaultPythonImage', $defaults.Python), @('DefaultJavaScriptImage', $defaults.JavaScript))) {
        if ($expected -and $pair[1] -ne $expected) { $problems += "ContainerSandboxOptions.$($pair[0]) is $($pair[1]), not the published sandbox image $expected" }
        elseif (-not $expected -and -not $pair[1].EndsWith("/$($script:Definitions.sandbox.Published)@$Index", [StringComparison]::Ordinal)) { $problems += "ContainerSandboxOptions.$($pair[0]) is $($pair[1]), not the sandbox image $Index" }
    }
    return $problems
}

# Writes the reference of the published sandbox image into the provider's defaults: the two static read-only fields and their documentation in
# ContainerSandboxOptions.cs. A field's value is not part of its public-API entry, so a new digest after a release changes no API line (the
# integration pass of 2026-12-24, third). The defaults were constants before, whose value is in their entry: a constant's line in
# PublicAPI.Unshipped.txt is still rewritten, and a constant already in PublicAPI.Shipped.txt is refused, since changing a shipped constant's
# value is a change of the shipped API, which the release's version check would call breaking. Returns what changed.
function Set-SandboxImageDefaults {
    param([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [string] $Reference, [string] $ApiFolder = (Split-Path $Path), [string] $Release)
    if ($Reference -cnotmatch '^[^@\s"]+/prism-agents-sandbox@sha256:[0-9a-f]{64}$') { throw "$Reference is not a published sandbox image, <registry>/prism-agents-sandbox@sha256:<digest>." }
    $shippedPath = Join-Path $ApiFolder 'PublicAPI.Shipped.txt'; $unshippedPath = Join-Path $ApiFolder 'PublicAPI.Unshipped.txt'
    $shipped = if (Test-Path $shippedPath) { [System.IO.File]::ReadAllText($shippedPath) } else { '' }
    foreach ($name in 'DefaultPythonImage', 'DefaultJavaScriptImage') {
        if ($shipped -match "(?m)^const Prism\.Agents\.Sandbox\.Container\.ContainerSandboxOptions\.$name = ") { throw "ContainerSandboxOptions.$name is in PublicAPI.Shipped.txt: its value cannot change without a change of the shipped API. Make the defaults static read-only fields, not constants, before the release (STATUS.md, section 4, WP-9.6)." }
    }
    $text = [System.IO.File]::ReadAllText($Path)
    $api = [System.IO.File]::ReadAllText($unshippedPath)
    $changed = @()
    $what = if ($Release) { "as release $Release publishes it" } else { 'as the release publishes it' }
    $docs = @{
        DefaultPythonImage     = "The default sandbox image of Prism-Agents (images/sandbox: Python 3.13 and Node.js 22), pinned by the digest of its multi-platform index, $what."
        DefaultJavaScriptImage = "The default sandbox image of Prism-Agents (images/sandbox: Python 3.13 and Node.js 22), pinned by the digest of its multi-platform index, $what; the same image as <see cref=""DefaultPythonImage""/>."
    }
    foreach ($name in 'DefaultPythonImage', 'DefaultJavaScriptImage') {
        $pattern = "(?<doc>/// <summary>)[^\n]*(?<end></summary>\r?\n\s*public (?<kind>static readonly|const) string $name = "")(?<value>[^""]*)(?<close>"";)"
        $m = [regex]::Match($text, $pattern)
        if (-not $m.Success) { throw "$Path has no documented default $name." }
        if ($m.Groups['value'].Value -ne $Reference) { $changed += "ContainerSandboxOptions.${name}: $($m.Groups['value'].Value) -> $Reference" }
        $text = $text.Remove($m.Index, $m.Length).Insert($m.Index, "/// <summary>$($docs[$name])$($m.Groups['end'].Value)$Reference$($m.Groups['close'].Value)")
        if ($m.Groups['kind'].Value -eq 'const') {
            $apiPattern = "(?m)^(const Prism\.Agents\.Sandbox\.Container\.ContainerSandboxOptions\.$name = "")[^""]*(""\s*->\s*string!)\s*$"
            if (-not [regex]::IsMatch($api, $apiPattern)) { throw "PublicAPI.Unshipped.txt has no line for ContainerSandboxOptions.$name." }
            $api = [regex]::Replace($api, $apiPattern, { param($x) "$($x.Groups[1].Value)$Reference$($x.Groups[2].Value)" })
        }
    }
    [System.IO.File]::WriteAllText($Path, $text)
    [System.IO.File]::WriteAllText($unshippedPath, $api)
    return $changed
}

# ---------------------------------------------------------------- the release's images and their publication

# The record of a release's images, build/release/images.json: for each, the repository it is published to, its index and platforms' digests,
# the archive and the bill of materials, and whether it is signed (never yet: signing is deferred by the owner's decision of 2026-12-23).
function Read-ReleaseImages {
    param([Parameter(Mandatory)] [string] $Path)
    if (-not (Test-Path $Path)) { return @() }
    @((Get-Content $Path -Raw | ConvertFrom-Json).images)
}

# The images of a release that are not signed. As for the packages, the release reports them, and only a step that requires signatures,
# such as publishing, fails on them.
function Test-ImageSignatures {
    param([AllowEmptyCollection()] [object[]] $Images = @(), [switch] $Required)
    $unsigned = @($Images | Where-Object { -not ($_.PSObject.Properties['signed'] -and $_.signed) } | ForEach-Object { "$($_.name)@$($_.index)" })
    [pscustomobject]@{ Unsigned = $unsigned; Passed = (-not $Required) -or $unsigned.Count -eq 0 }
}

# What publishing a release's images does, step by step: copy each archive to its repository, tagged with the release's version, with every
# platform and with the digests kept (skopeo refuses a copy that would change one), writing the digest of what it pushed to a file that is
# then compared with the index that was built. Returns the steps; build.ps1 publish-images runs them, or with -DryRun prints them.
function Get-ImagePublishPlan {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Images, [Parameter(Mandatory)] [string] $Registry, [Parameter(Mandatory)] [string] $Version, [Parameter(Mandatory)] [string] $ReleaseRoot)
    foreach ($image in $Images) {
        $repository = "$($Registry.TrimEnd('/'))/$($script:Definitions[$image.name].Published)"
        $archive = Join-Path $ReleaseRoot $image.archive
        $digestFile = Join-Path $ReleaseRoot "images/$($image.name).published-digest"
        [pscustomobject]@{
            Name = $image.name; Index = $image.index; Repository = $repository; Archive = $archive; DigestFile = $digestFile
            Reference = Get-PublishedImageReference -Registry $Registry -Name $image.name -Index $image.index
            Copy = @('copy', '--all', '--preserve-digests', '--digestfile', $digestFile, "oci-archive:$archive", "docker://${repository}:$Version")
        }
    }
}

# Whether what a registry received is the image that was built: the digest skopeo wrote after pushing, against the recorded index.
function Test-PublishedDigest {
    param([Parameter(Mandatory)] [string] $DigestFile, [Parameter(Mandatory)] [string] $Index)
    if (-not (Test-Path $DigestFile)) { return "No digest was written for the push of $Index." }
    $pushed = (Get-Content $DigestFile -Raw).Trim()
    if ($pushed -ne $Index) { return "The registry received $pushed, not the index that was built and scanned, $Index." }
    return $null
}

Export-ModuleMember -Function Get-ImageNames, Get-ReleaseImageNames, Get-ReleasePlatforms, Get-ImageDefinition, Read-ImageLock, Get-ImageBases, Test-ImageBasesPinned, Get-ImageEpoch,
    Get-ImageBuildArguments, Invoke-ImageBuild, Get-ImageContents, Test-ExecutorImageRuns, Test-HostImageRuns, Invoke-Image, Write-ImageLock, Get-OciArchiveManifests, Export-ImageArchive,
    Get-ImageScanExceptions, Invoke-ImageScan, Get-SandboxImageDefaults, Get-PublishedImageReference, Test-SandboxImageDefaults, Set-SandboxImageDefaults,
    Read-ReleaseImages, Test-ImageSignatures, Get-ImagePublishPlan, Test-PublishedDigest, Split-Platforms
