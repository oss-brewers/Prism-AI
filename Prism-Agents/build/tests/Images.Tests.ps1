# Pester 3 tests of the images' build, release and publication (build/scripts/Images.psm1, WP-9.6; WP-6.6, WP-6.7) that need no container
# engine: the bases pinned by digest, the arguments of a build, the scan's exceptions, the lock, the multi-platform archive's digests, the
# sandbox image written into the provider's defaults, the signatures and the publication's steps. The builds themselves run by build.ps1
# (sandbox-image, executor-image, release-images) on an engine.
# Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Images.psm1') -Force
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

Describe 'The bases of the images' {
    It 'are read from the build arguments of a Dockerfile' {
        Set-Content "$TestDrive/Dockerfile" "ARG SDK_IMAGE=example/sdk:1@sha256:$('a' * 64)`nARG RUNTIME_IMAGE=example/runtime:1`nFROM `${SDK_IMAGE}"
        $bases = Get-ImageBases -Dockerfile "$TestDrive/Dockerfile"
        ($bases.Keys -join ',') | Should Be 'sdk,runtime'
        $problems = @(Test-ImageBasesPinned -Bases $bases)
        $problems.Count | Should Be 1
        $problems[0] | Should Match 'runtime \(example/runtime:1\) is not pinned by digest'
    }

    It 'are every one pinned by digest in both images of Prism-Agents' {
        foreach ($name in Get-ImageNames) {
            $bases = Get-ImageBases -Dockerfile (Get-ImageDefinition -Root $root -Name $name).Dockerfile
            "${name}: $(@(Test-ImageBasesPinned -Bases $bases) -join '; ')" | Should Be "${name}: "
        }
        (Get-ImageBases -Dockerfile (Get-ImageDefinition -Root $root -Name executor).Dockerfile).Keys -join ',' | Should Be 'sdk,runtime'
    }
}

Describe 'The images of a release' {
    It 'are every image but the reference host''s, which deploy/ runs and no release publishes (WP-8.12)' {
        (Get-ReleaseImageNames) -join ',' | Should Be 'sandbox,executor'
        (Get-ImageNames) -contains 'host' | Should Be $true
        (Get-ImageDefinition -Root $root -Name host).Release | Should Be $false
        $arguments = (Get-ImageBuildArguments -Definition (Get-ImageDefinition -Root $root -Name host) -Platforms 'linux/amd64' -Epoch 1798070400 -Version '1.0.0' -Revision 'abc') -join ' '
        $arguments | Should Match '--build-context suite='
        $arguments | Should Match 'images[\\/]host[\\/]Dockerfile'
        $arguments | Should Match '--build-arg SOURCE_REVISION=abc'
    }
}

Describe 'Get-ImageBuildArguments' {
    It 'builds the executor from the root with the suite''s licence as a named context, stamped with the version and the commit' {
        $arguments = Get-ImageBuildArguments -Definition (Get-ImageDefinition -Root $root -Name executor) -Platforms 'linux/amd64,linux/arm64' -Epoch 1798070400 -Version '1.0.0-rc.1' -Revision 'abc'
        $text = $arguments -join ' '
        $text | Should Match '--platform linux/amd64,linux/arm64'
        $text | Should Match '--build-arg SOURCE_DATE_EPOCH=1798070400'
        $text | Should Match '--build-context suite='
        $text | Should Match '--build-arg VERSION=1\.0\.0-rc\.1'
        $text | Should Match '--build-arg SOURCE_REVISION=abc'
        $text | Should Match '--provenance=false --sbom=false'
        $text | Should Not Match '--no-cache'
    }

    It 'builds the sandbox from its folder alone, never stamped, and without the cache when asked' {
        $text = (Get-ImageBuildArguments -Definition (Get-ImageDefinition -Root $root -Name sandbox) -Platforms 'linux/amd64' -Epoch 1 -Version '1.0.0' -Revision 'abc' -NoCache) -join ' '
        $text | Should Not Match 'build-context|VERSION=|SOURCE_REVISION='
        $text | Should Match '--no-cache'
    }
}

Describe 'Get-ImageScanExceptions' {
    It 'accepts the findings whose expiry has not passed, refuses a line without a reason, and accepts nothing without the file' {
        Set-Content "$TestDrive/exceptions.txt" "# a comment`nCVE-1|2027-01-31|a reason`nCVE-2|2026-12-01|expired"
        (Get-ImageScanExceptions -Path "$TestDrive/exceptions.txt" -Today ([datetime]'2026-12-24')) -join ',' | Should Be 'CVE-1'
        Set-Content "$TestDrive/bad.txt" 'CVE-3|2027-01-31|'
        $threw = $false
        try { Get-ImageScanExceptions -Path "$TestDrive/bad.txt" -Today ([datetime]'2026-12-24') | Out-Null } catch { $threw = $true }
        $threw | Should Be $true
        @(Get-ImageScanExceptions -Path "$TestDrive/none.txt" -Today ([datetime]'2026-12-24')).Count | Should Be 0
    }
}

Describe 'The lock of the sandbox image' {
    It 'is written back unchanged from what it records, so the release adds its index and nothing else' {
        $copy = "$TestDrive/root"
        New-Item -ItemType Directory "$copy/images/sandbox" -Force | Out-Null
        Copy-Item (Join-Path $root 'images/sandbox/Dockerfile'), (Join-Path $root 'images/sandbox/image.lock.json') "$copy/images/sandbox"
        $lock = Read-ImageLock -Root $copy -Name sandbox
        $contents = [ordered]@{ python = $lock.python; node = $lock.node; libraries = $lock.libraries }
        $index = if ($lock.ContainsKey('index')) { $lock.index } else { $null }
        Write-ImageLock -Root $copy -Name sandbox -Epoch $lock.sourceDateEpoch -Bases (Get-ImageBases -Dockerfile "$copy/images/sandbox/Dockerfile") -Platforms $lock.platforms -Contents $contents -Index $index
        [System.IO.File]::ReadAllText("$copy/images/sandbox/image.lock.json") | Should BeExactly ([System.IO.File]::ReadAllText((Join-Path $root 'images/sandbox/image.lock.json')) -replace "`r`n", "`n")
    }
}

Describe 'Get-OciArchiveManifests' {
    function New-Layout([string] $Folder, [object] $Inner) {
        New-Item -ItemType Directory "$Folder/blobs/sha256" -Force | Out-Null
        $innerJson = $Inner | ConvertTo-Json -Depth 8 -Compress
        $hex = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($innerJson))).ToLowerInvariant()
        [System.IO.File]::WriteAllText("$Folder/blobs/sha256/$hex", $innerJson)
        $layout = @{ schemaVersion = 2; manifests = @(@{ mediaType = $Inner.mediaType; digest = "sha256:$hex"; size = $innerJson.Length }) } | ConvertTo-Json -Depth 8 -Compress
        [System.IO.File]::WriteAllText("$Folder/index.json", $layout)
        [System.Formats.Tar.TarFile]::CreateFromDirectory($Folder, "$Folder.tar", $false)
        [pscustomobject]@{ Path = "$Folder.tar"; Index = "sha256:$hex" }
    }

    It 'reads the index and the digest of each platform''s image' {
        $inner = [ordered]@{ schemaVersion = 2; mediaType = 'application/vnd.docker.distribution.manifest.list.v2+json'; manifests = @(
                [ordered]@{ mediaType = 'application/vnd.docker.distribution.manifest.v2+json'; digest = 'sha256:0a'; size = 1; platform = [ordered]@{ architecture = 'amd64'; os = 'linux' } },
                [ordered]@{ mediaType = 'application/vnd.docker.distribution.manifest.v2+json'; digest = 'sha256:0b'; size = 1; platform = [ordered]@{ architecture = 'arm64'; os = 'linux' } }) }
        $archive = New-Layout "$TestDrive/multi" $inner
        $read = Get-OciArchiveManifests -Path $archive.Path
        $read.Index | Should Be $archive.Index
        $read.Platforms['linux/amd64'] | Should Be 'sha256:0a'
        $read.Platforms['linux/arm64'] | Should Be 'sha256:0b'
    }

    It 'refuses an archive of one platform''s image, which a release does not publish' {
        $archive = New-Layout "$TestDrive/single" ([ordered]@{ schemaVersion = 2; mediaType = 'application/vnd.oci.image.manifest.v1+json'; layers = @() })
        $threw = $false
        try { Get-OciArchiveManifests -Path $archive.Path | Out-Null } catch { $threw = $_.Exception.Message -match 'not a multi-platform index' }
        $threw | Should Be $true
    }
}

Describe 'The sandbox image in the provider''s defaults' {
    $index = "sha256:$('c' * 64)"
    # The defaults as static read-only fields, whose value is not in their public-API entry, and as the constants they were before.
    $source = @'
public sealed class ContainerSandboxOptions
{
    /// <summary>Python 3.13 (slim), pinned by the digest of its multi-platform index; Prism-RAG's stock image until the first release.</summary>
    public static readonly string DefaultPythonImage = "python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7";

    /// <summary>Node.js 22 (slim), pinned by the digest of its multi-platform index.</summary>
    public static readonly string DefaultJavaScriptImage = "node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb";
}
'@
    $unshipped = @'
#nullable enable
static readonly Prism.Agents.Sandbox.Container.ContainerSandboxOptions.DefaultPythonImage -> string!
Prism.Agents.Sandbox.Container.ContainerSandboxOptions.PythonImage.get -> string!
static readonly Prism.Agents.Sandbox.Container.ContainerSandboxOptions.DefaultJavaScriptImage -> string!
'@
    $constSource = $source -replace 'public static readonly string', 'public const string'
    $constUnshipped = @'
#nullable enable
const Prism.Agents.Sandbox.Container.ContainerSandboxOptions.DefaultPythonImage = "python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7" -> string!
Prism.Agents.Sandbox.Container.ContainerSandboxOptions.PythonImage.get -> string!
const Prism.Agents.Sandbox.Container.ContainerSandboxOptions.DefaultJavaScriptImage = "node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb" -> string!
'@
    function New-Options([string] $Folder, [string] $Shipped = '#nullable enable', [switch] $Constants) {
        New-Item -ItemType Directory $Folder -Force | Out-Null
        [System.IO.File]::WriteAllText("$Folder/ContainerSandboxOptions.cs", $(if ($Constants) { $constSource } else { $source }))
        [System.IO.File]::WriteAllText("$Folder/PublicAPI.Unshipped.txt", $(if ($Constants) { $constUnshipped } else { $unshipped }))
        [System.IO.File]::WriteAllText("$Folder/PublicAPI.Shipped.txt", $Shipped)
        "$Folder/ContainerSandboxOptions.cs"
    }

    It 'names the published image by registry, image and index digest, and refuses what is not one' {
        Get-PublishedImageReference -Registry 'ghcr.io/example/' -Name sandbox -Index $index | Should Be "ghcr.io/example/prism-agents-sandbox@$index"
        Get-PublishedImageReference -Registry 'registry.example:5000/a/b' -Name executor -Index $index | Should Be "registry.example:5000/a/b/prism-agents-executor@$index"
        foreach ($bad in @(@('ghcr.io/Example', $index), @('ghcr.io/example', 'sha256:short'), @('ghcr.io/example x', $index))) {
            $threw = $false
            try { Get-PublishedImageReference -Registry $bad[0] -Name sandbox -Index $bad[1] | Out-Null } catch { $threw = $true }
            "$($bad -join ' ') refused: $threw" | Should Be "$($bad -join ' ') refused: True"
        }
    }

    It 'are not the release''s image before the step and are after it, in the source and in the public-API lines, and only there' {
        $path = New-Options "$TestDrive/options"
        $reference = "ghcr.io/example/prism-agents-sandbox@$index"
        @(Test-SandboxImageDefaults -Path $path -Index $index -Registry 'ghcr.io/example').Count | Should Be 2
        $changes = @(Set-SandboxImageDefaults -Path $path -Reference $reference -Release '1.0.0')
        $changes.Count | Should Be 2
        @(Test-SandboxImageDefaults -Path $path -Index $index -Registry 'ghcr.io/example').Count | Should Be 0
        @(Test-SandboxImageDefaults -Path $path -Index $index).Count | Should Be 0
        @(Test-SandboxImageDefaults -Path $path -Index $index -Registry 'ghcr.io/other').Count | Should Be 2
        $defaults = Get-SandboxImageDefaults -Path $path
        $defaults.Python | Should Be $reference
        $defaults.JavaScript | Should Be $reference
        $text = [System.IO.File]::ReadAllText($path)
        $text | Should Match 'as release 1\.0\.0 publishes it'
        $text | Should Not Match 'Prism-RAG'
        $text | Should Match ([regex]::Escape("public static readonly string DefaultPythonImage = ""$reference"";"))
        [System.IO.File]::ReadAllText("$TestDrive/options/PublicAPI.Unshipped.txt") | Should Be $unshipped
        @(Set-SandboxImageDefaults -Path $path -Reference $reference).Count | Should Be 0
    }

    It 'rewrites the public-API lines of defaults that are still constants, whose value is in their entry' {
        $path = New-Options "$TestDrive/constants" -Constants
        $reference = "ghcr.io/example/prism-agents-sandbox@$index"
        @(Set-SandboxImageDefaults -Path $path -Reference $reference).Count | Should Be 2
        (Get-SandboxImageDefaults -Path $path).JavaScript | Should Be $reference
        $api = [System.IO.File]::ReadAllText("$TestDrive/constants/PublicAPI.Unshipped.txt")
        $api | Should Match ([regex]::Escape("ContainerSandboxOptions.DefaultPythonImage = ""$reference"" -> string!"))
        $api | Should Match ([regex]::Escape("ContainerSandboxOptions.DefaultJavaScriptImage = ""$reference"" -> string!"))
        $api | Should Match 'PythonImage\.get -> string!'
    }

    It 'refuses a constant that a release has shipped, and a reference that is not a published sandbox image' {
        $path = New-Options "$TestDrive/shipped" -Constants -Shipped "#nullable enable`nconst Prism.Agents.Sandbox.Container.ContainerSandboxOptions.DefaultPythonImage = ""x"" -> string!"
        $threw = $false
        try { Set-SandboxImageDefaults -Path $path -Reference "ghcr.io/example/prism-agents-sandbox@$index" | Out-Null } catch { $threw = $_.Exception.Message -match 'PublicAPI.Shipped.txt' }
        $threw | Should Be $true
        $path = New-Options "$TestDrive/other"
        $threw = $false
        try { Set-SandboxImageDefaults -Path $path -Reference "ghcr.io/example/prism-agents-executor@$index" | Out-Null } catch { $threw = $true }
        $threw | Should Be $true
        (Get-SandboxImageDefaults -Path $path).Python | Should Match '^python:3\.13-slim@'
    }

    It 'read the container provider''s source as it is' {
        $defaults = Get-SandboxImageDefaults -Path (Join-Path $root 'src/Prism.Agents.Sandbox.Container/ContainerSandboxOptions.cs')
        $defaults.Python | Should Match '@sha256:[0-9a-f]{64}$'
        $defaults.JavaScript | Should Match '@sha256:[0-9a-f]{64}$'
    }
}

Describe 'The publication of the images' {
    $index = "sha256:$('d' * 64)"
    $images = @(
        [pscustomobject]@{ name = 'sandbox'; index = $index; archive = 'images/sandbox.oci.tar'; signed = $false },
        [pscustomobject]@{ name = 'executor'; index = $index; archive = 'images/executor.oci.tar' })

    It 'reports the unsigned images, and refuses them when signatures are required' {
        $report = Test-ImageSignatures -Images $images
        $report.Unsigned.Count | Should Be 2
        $report.Passed | Should Be $true
        (Test-ImageSignatures -Images $images -Required).Passed | Should Be $false
        (Test-ImageSignatures -Images @([pscustomobject]@{ name = 'sandbox'; index = $index; signed = $true }) -Required).Passed | Should Be $true
    }

    It 'copies each archive with every platform and its digests kept, tagged with the version, and records the digest pushed' {
        $plan = @(Get-ImagePublishPlan -Images $images -Registry 'ghcr.io/example' -Version '1.0.0' -ReleaseRoot $TestDrive)
        $plan.Count | Should Be 2
        $plan[0].Reference | Should Be "ghcr.io/example/prism-agents-sandbox@$index"
        $copy = $plan[0].Copy -join ' '
        $copy | Should Match '^copy --all --preserve-digests --digestfile '
        $copy | Should Match 'oci-archive:.*sandbox\.oci\.tar docker://ghcr\.io/example/prism-agents-sandbox:1\.0\.0$'
        $plan[1].Copy[-1] | Should Be 'docker://ghcr.io/example/prism-agents-executor:1.0.0'
    }

    It 'fails when the registry received another digest than the index that was built, or none' {
        Set-Content "$TestDrive/pushed" "$index`n"
        Test-PublishedDigest -DigestFile "$TestDrive/pushed" -Index $index | Should Be $null
        Test-PublishedDigest -DigestFile "$TestDrive/pushed" -Index "sha256:$('e' * 64)" | Should Match 'received sha256:d'
        Test-PublishedDigest -DigestFile "$TestDrive/missing" -Index $index | Should Match 'No digest was written'
    }
}
