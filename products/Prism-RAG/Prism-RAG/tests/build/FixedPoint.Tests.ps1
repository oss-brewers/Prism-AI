# The archive of the platform's fixed point (work package C0.2): its manifest agrees with the tagged tree, and it holds
# every conformance kit the platform has.
BeforeDiscovery {
    $script:tag = 'prism-rag-platform-fixed-point'
    $script:hasTag = [bool](& git rev-parse -q --verify "refs/tags/$tag" 2>$null)
}

Describe 'fixed-point archive' -Skip:(-not $hasTag) {
    BeforeAll {
        $solutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $output = Join-Path ([System.IO.Path]::GetTempPath()) "prismrag-fixed-point-$([guid]::NewGuid().ToString('n'))"
        & (Join-Path $solutionRoot 'build/fixed-point.ps1') -Output $output 6>$null
        $manifest = Get-Content -Raw (Join-Path $output 'manifest.json') | ConvertFrom-Json
        $repositoryRoot = (& git -C $solutionRoot rev-parse --show-toplevel).Trim()
        $prefix = [System.IO.Path]::GetRelativePath($repositoryRoot, $solutionRoot).Replace('\', '/').TrimEnd('/') + '/'
    }

    AfterAll { Remove-Item -LiteralPath $output -Recurse -Force -ErrorAction SilentlyContinue }

    It 'names the tag and the commit it points at' {
        $manifest.tag | Should -Be 'prism-rag-platform-fixed-point'
        $manifest.commit | Should -Be ((& git rev-list -n 1 $manifest.tag).Trim())
    }

    It 'hashes each file as the tagged tree holds it' {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        foreach ($entry in $manifest.files) {
            $path = Join-Path $output $entry.path
            # The extracted bytes are the tagged tree's blob (same git object id) ...
            (& git hash-object --no-filters $path).Trim() | Should -Be ((& git -C $repositoryRoot rev-parse "$($manifest.commit):$($prefix)$($entry.path)").Trim())
            # ... and the manifest's hash is theirs.
            [Convert]::ToHexString($sha.ComputeHash([System.IO.File]::ReadAllBytes($path))).ToLowerInvariant() | Should -Be $entry.sha256
        }
    }

    It 'holds every TCK- kit of the tagged conformance project' {
        $expected = @('TCK-BLOB', 'TCK-CHUNKER', 'TCK-COMPILER', 'TCK-CONNECTOR', 'TCK-MODEL-CHAT', 'TCK-MODEL-EMBED', 'TCK-MODEL-RERANK',
            'TCK-PARSER', 'TCK-QUEUE', 'TCK-SANDBOX', 'TCK-SEARCH', 'TCK-WORKFLOWHOST', 'TCK-NODE', 'TCK-TOOL', 'TCK-CHANNEL')
        foreach ($kit in $expected) { $manifest.kits | Should -Contain $kit }
    }

    It 'holds the sandbox escape tests and the outbound guard vectors' {
        ($manifest.files.path | Where-Object { $_ -like 'tests/PrismRag.SandboxExecutor.Tests/*' }).Count | Should -BeGreaterThan 0
        ($manifest.files.path | Where-Object { $_ -like 'tests/PrismRag.Infrastructure.Tests/Http/*' }).Count | Should -BeGreaterThan 0
    }
}
