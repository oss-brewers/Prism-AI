BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/Tools.psm1') -Force

    $script:Root = Join-Path ([System.IO.Path]::GetTempPath()) "prismrag-tools-$([guid]::NewGuid().ToString('n'))"
    New-Item -ItemType Directory -Force -Path $script:Root | Out-Null

    # The pins of one binary, whose download is the text "content" (its SHA-256 below).
    function New-Pins([string]$Sha256) {
        return @{
            binaries = @{
                sample = @{
                    version   = '1.0.0'
                    platforms = @{ 'test-amd64' = @{ url = 'https://example.com/sample'; sha256 = $Sha256; file = 'sample' } }
                }
            }
        }
    }

    $script:ContentSha256 = 'ed7002b439e9ac845f22357d822bac1444730fbdb6016d3ec9432297b9ec9f73'
}

AfterAll {
    Remove-Item -LiteralPath $script:Root -Recurse -Force -ErrorAction SilentlyContinue
}

Describe 'Install-PinnedTool' {
    BeforeEach {
        Remove-Item -LiteralPath (Join-Path $script:Root 'artifacts') -Recurse -Force -ErrorAction SilentlyContinue
        Mock -ModuleName Tools Invoke-WebRequest { [System.IO.File]::WriteAllText($OutFile, 'content') }
    }

    It 'keeps a download whose checksum is the pin and returns its path' {
        $path = Install-PinnedTool -Name sample -SolutionRoot $script:Root -Platform 'test-amd64' -Pins (New-Pins $script:ContentSha256) 6>$null

        $path | Should -Be (Join-Path $script:Root 'artifacts/tools/sample-1.0.0/sample')
        [System.IO.File]::ReadAllText($path) | Should -Be 'content'
    }

    It 'refuses a download whose checksum differs from the pin, and leaves nothing behind' {
        { Install-PinnedTool -Name sample -SolutionRoot $script:Root -Platform 'test-amd64' -Pins (New-Pins ('0' * 64)) 6>$null } | Should -Throw '*SHA-256*'

        Get-ChildItem -LiteralPath (Join-Path $script:Root 'artifacts/tools/sample-1.0.0') -File | Should -BeNullOrEmpty
    }

    It 'downloads nothing when the tool is there already' {
        Install-PinnedTool -Name sample -SolutionRoot $script:Root -Platform 'test-amd64' -Pins (New-Pins $script:ContentSha256) 6>$null | Out-Null
        Install-PinnedTool -Name sample -SolutionRoot $script:Root -Platform 'test-amd64' -Pins (New-Pins $script:ContentSha256) 6>$null | Out-Null

        Should -Invoke -ModuleName Tools Invoke-WebRequest -Times 1 -Exactly
    }

    It 'names the platforms it has when this one is not pinned' {
        { Install-PinnedTool -Name sample -SolutionRoot $script:Root -Platform 'other-arm64' -Pins (New-Pins $script:ContentSha256) } | Should -Throw '*test-amd64*'
    }
}

Describe 'build/tools.json' {
    BeforeAll {
        $script:Pins = Get-ToolPins (Join-Path $PSScriptRoot '../..')
    }

    It 'pins every binary by an https address and a SHA-256, for Windows and both Linux architectures' {
        foreach ($name in $script:Pins.binaries.Keys) {
            $platforms = $script:Pins.binaries[$name].platforms
            @($platforms.Keys) | Should -Contain 'windows-amd64' -Because $name
            @($platforms.Keys) | Should -Contain 'linux-amd64' -Because $name
            @($platforms.Keys) | Should -Contain 'linux-arm64' -Because $name
            foreach ($pin in $platforms.Values) {
                $pin.url | Should -Match '^https://'
                $pin.sha256 | Should -Match '^[0-9a-f]{64}$'
            }
        }
    }

    It 'pins every image by digest and every manifest by its SHA-256' {
        foreach ($image in $script:Pins.images.Values) { $image.image | Should -Match '^[^@]+:[^@]+@sha256:[0-9a-f]{64}$' }
        foreach ($manifest in $script:Pins.manifests.Values) { $manifest.sha256 | Should -Match '^[0-9a-f]{64}$' }
    }

    It 'pins permissively licensed tools only' {
        $licences = @($script:Pins.binaries.Values + $script:Pins.images.Values + $script:Pins.manifests.Values | ForEach-Object { $_.licence })

        $licences | Should -Not -BeNullOrEmpty
        $licences | ForEach-Object { $_ | Should -BeIn @('Apache-2.0', 'MIT') }
    }
}

Describe 'Get-ToolPlatform' {
    It 'names this machine as the pins do' {
        Get-ToolPlatform | Should -Match '^(windows|linux|darwin)-(amd64|arm64)$'
    }
}
