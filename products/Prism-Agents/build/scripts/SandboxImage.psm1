# The default sandbox image's build, scan and lock (WP-6.7; design 10, section 10; images/sandbox/packages.md), for build.ps1's targets
# sandbox-image and sandbox-image-scan. Since WP-9.6 both images of Prism-Agents (the sandbox's and the executor's) are built by Images.psm1;
# these are the sandbox's names for it. The image is built with BuildKit into the machine's image store and pushed nowhere.

Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'Images.psm1')

function Read-SandboxImageLock([string] $Root) { Read-ImageLock -Root $Root -Name sandbox }

function Get-SandboxScanExceptions([string] $Root, [datetime] $Today) { Get-ImageScanExceptions -Path (Get-ImageDefinition -Root $Root -Name sandbox).Exceptions -Today $Today }

function Invoke-SandboxImage {
    param([string] $Root, [string[]] $Platforms = @('linux/amd64'), [switch] $Verify)
    Invoke-Image -Root $Root -Name sandbox -Platforms $Platforms -Verify:$Verify
}

function Invoke-SandboxImageScan {
    param([string] $Root)
    Invoke-ImageScan -Root $Root -Name sandbox | Out-Null
}

Export-ModuleMember -Function Invoke-SandboxImage, Invoke-SandboxImageScan, Get-SandboxScanExceptions, Read-SandboxImageLock
