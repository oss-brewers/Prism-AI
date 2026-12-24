# The pinned tools of build/tools.json (WP-9.7): binaries downloaded into artifacts/tools/<name>-<version>, each checked
# against its SHA-256 before it is used, and nothing installed on the machine.

Set-StrictMode -Version Latest

<# Reads build/tools.json. #>
function Get-ToolPins([Parameter(Mandatory)][string]$SolutionRoot) {
    return Get-Content -Raw -LiteralPath (Join-Path $SolutionRoot 'build/tools.json') | ConvertFrom-Json -AsHashtable
}

<# The platform of this machine as the pins name it: windows-amd64, linux-amd64 or linux-arm64. #>
function Get-ToolPlatform {
    $os = if ($IsWindows) { 'windows' } elseif ($IsLinux) { 'linux' } elseif ($IsMacOS) { 'darwin' } else { 'unknown' }
    $arch = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
        'X64' { 'amd64' }
        'Arm64' { 'arm64' }
        default { "$_".ToLowerInvariant() }
    }
    return "$os-$arch"
}

<# The SHA-256 of a file, as lower-case hexadecimal. #>
function Get-Sha256([Parameter(Mandatory)][string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

<#
    The path of a pinned binary, downloaded and checked first when it is not there yet. A download whose checksum differs
    from the pin is deleted and the call fails: nothing unchecked is ever run.
#>
function Install-PinnedTool {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$SolutionRoot,
        [string]$Platform = (Get-ToolPlatform),
        [hashtable]$Pins = (Get-ToolPins $SolutionRoot)
    )

    if (-not $Pins.binaries.ContainsKey($Name)) { throw "build/tools.json pins no binary '$Name'." }
    $tool = $Pins.binaries[$Name]
    if (-not $tool.platforms.ContainsKey($Platform)) {
        throw "build/tools.json pins no build of $Name for $Platform; it has $(@($tool.platforms.Keys) -join ', ')."
    }

    $pin = $tool.platforms[$Platform]
    $folder = Join-Path $SolutionRoot "artifacts/tools/$Name-$($tool.version)"
    $path = Join-Path $folder $pin.file
    if (Test-Path -LiteralPath $path) { return $path }

    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $download = Join-Path $folder ([System.IO.Path]::GetFileName(([uri]$pin.url).AbsolutePath) + '.download')
    Write-Host "Downloading $Name $($tool.version) for $Platform"
    Invoke-WebRequest -Uri $pin.url -OutFile $download -UseBasicParsing
    $actual = Get-Sha256 $download
    if ($actual -ne $pin.sha256) {
        Remove-Item -LiteralPath $download -Force
        throw "The download of $Name $($tool.version) has the SHA-256 $actual, not the $($pin.sha256) of build/tools.json."
    }

    $url = $pin.url
    if ($url.EndsWith('.zip')) {
        Expand-Archive -LiteralPath $download -DestinationPath $folder -Force
        Remove-Item -LiteralPath $download -Force
    }
    elseif ($url.EndsWith('.tar.gz')) {
        & tar -xzf $download -C $folder $pin.file
        if ($LASTEXITCODE -ne 0) { throw "tar could not unpack $download." }
        Remove-Item -LiteralPath $download -Force
    }
    else {
        Move-Item -LiteralPath $download -Destination $path -Force
    }

    if (-not $IsWindows) { & chmod +x $path }
    if (-not (Test-Path -LiteralPath $path)) { throw "The download of $Name did not hold $($pin.file)." }
    return $path
}

<# The path of a pinned manifest (KEDA's release), downloaded and checked first when it is not there yet. #>
function Save-PinnedManifest {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$SolutionRoot,
        [hashtable]$Pins = (Get-ToolPins $SolutionRoot)
    )

    if (-not $Pins.manifests.ContainsKey($Name)) { throw "build/tools.json pins no manifest '$Name'." }
    $pin = $Pins.manifests[$Name]
    $folder = Join-Path $SolutionRoot "artifacts/tools/$Name-$($pin.version)"
    $path = Join-Path $folder ([System.IO.Path]::GetFileName(([uri]$pin.url).AbsolutePath))
    if ((Test-Path -LiteralPath $path) -and (Get-Sha256 $path) -eq $pin.sha256) { return $path }

    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    Invoke-WebRequest -Uri $pin.url -OutFile $path -UseBasicParsing
    $actual = Get-Sha256 $path
    if ($actual -ne $pin.sha256) {
        Remove-Item -LiteralPath $path -Force
        throw "The download of the $Name manifest has the SHA-256 $actual, not the $($pin.sha256) of build/tools.json."
    }

    return $path
}

<# The image of a pinned tool that runs in Docker, by digest. #>
function Get-PinnedImage([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][hashtable]$Pins) {
    if (-not $Pins.images.ContainsKey($Name)) { throw "build/tools.json pins no image '$Name'." }
    return $Pins.images[$Name].image
}

Export-ModuleMember -Function Get-ToolPins, Get-ToolPlatform, Get-Sha256, Install-PinnedTool, Save-PinnedManifest, Get-PinnedImage
