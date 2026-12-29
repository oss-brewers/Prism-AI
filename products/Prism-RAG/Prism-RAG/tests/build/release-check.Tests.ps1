BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/ReleaseCheck.psm1') -Force
    $solutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
    $releaseCheck = [System.IO.File]::ReadAllText((Join-Path $solutionRoot 'build/targets/release-check.ps1'))
}

Describe 'Get-RequirementPriority' {
    It 'reads the priority of each functional and platform requirement, and leaves out the quality requirements' {
        $text = @'
| Id | Requirement | Priority |
|---|---|---|
| RAG-KNW-1 | A dataset is created | Must |
| RAG-KNW-6 | Something | with a pipe | Should |
| RAG-EXT-2 | Wanted later | Could |
| RAG-PERF-1 | Retrieval is fast | Load test |
'@

        $priorities = Get-RequirementPriority -Text $text

        @($priorities.Keys) | Should -Be @('RAG-KNW-1', 'RAG-KNW-6', 'RAG-EXT-2')
        $priorities['RAG-KNW-1'] | Should -Be 'Must'
        $priorities['RAG-KNW-6'] | Should -Be 'Should'
    }
}

Describe 'Test-Traceability' {
    BeforeAll {
        $matrix = @'
| Requirement | Priority | State | Work packages | Proving tests |
|---|---|---|---|---|
| RAG-KNW-1 | Must | New or changed | C4.4 | `Parity.Tests`, `PresentTests`, `TCK-SEARCH` … |
| RAG-KNW-2 | Must | Exists | C0.1, C3.7 | The existing suites of Knowledge |
| RAG-KNW-3 | Must | New or changed | C1.1 | `GoneTests`, `PrismRag.Gone.Tests` |
| RAG-KNW-4 | Must | New or changed | C1.1 | — |
| RAG-KNW-6 | Should | New or changed | C1.1 | `AlsoGoneTests` |
'@
        $script:rows = Get-TraceabilityRow -Text $matrix
    }

    It 'reads the rows with the names their proof quotes' {
        $rows['RAG-KNW-1'].Names | Should -Be @('Parity.Tests', 'PresentTests', 'TCK-SEARCH')
        $rows['RAG-KNW-2'].State | Should -Be 'Exists'
        $rows['RAG-KNW-2'].Names.Count | Should -Be 0
    }

    It 'names a Must requirement without a row or a proof, and the classes and projects that do not exist' {
        $priorities = [ordered]@{ 'RAG-KNW-1' = 'Must'; 'RAG-KNW-2' = 'Must'; 'RAG-KNW-3' = 'Must'; 'RAG-KNW-4' = 'Must'; 'RAG-KNW-5' = 'Must'; 'RAG-KNW-6' = 'Should' }

        $missing = @(Test-Traceability -Priorities $priorities -Rows $rows -Classes @('PresentTests') -Projects @('PrismRag.Parity.Tests'))

        $missing | Should -Be @(
            'RAG-KNW-3: no test class GoneTests'
            'RAG-KNW-3: no test project PrismRag.Gone.Tests'
            'RAG-KNW-4: no proving test in the traceability matrix'
            'RAG-KNW-5: not in the traceability matrix')
    }

    It 'finds nothing missing when every named class and project exists' {
        $priorities = [ordered]@{ 'RAG-KNW-1' = 'Must'; 'RAG-KNW-2' = 'Must' }

        @(Test-Traceability -Priorities $priorities -Rows $rows -Classes @('PresentTests') -Projects @('PrismRag.Parity.Tests')).Count | Should -Be 0
    }
}

Describe 'Get-TestClassName' {
    It 'reads the classes of the C# tests and the test files of the clients, not the build output' {
        $root = Join-Path $TestDrive 'solution'
        foreach ($folder in 'tests/A.Tests', 'tests/A.Tests/obj', 'src/Clients/client-ts/src', 'src/Clients/client-ts/node_modules/x') {
            New-Item -ItemType Directory -Force -Path (Join-Path $root $folder) | Out-Null
        }
        Set-Content -LiteralPath (Join-Path $root 'tests/A.Tests/One.cs') -Value 'public sealed class OneTests { } internal static class Helper { }'
        Set-Content -LiteralPath (Join-Path $root 'tests/A.Tests/obj/Gen.cs') -Value 'class GeneratedTests { }'
        Set-Content -LiteralPath (Join-Path $root 'src/Clients/client-ts/src/MarkdownView.test.tsx') -Value ''
        Set-Content -LiteralPath (Join-Path $root 'src/Clients/client-ts/node_modules/x/Other.test.ts') -Value ''

        $names = @(Get-TestClassName -SolutionRoot $root | Sort-Object)

        $names | Should -Be @('Helper', 'MarkdownView', 'OneTests')
    }
}

Describe 'Get-PreReleaseDependency' {
    It 'names each pre-release package once per project, says whether the project may have one, and spares no PrismAI package' {
        $lock = Join-Path $TestDrive 'PrismRag.Knowledge/packages.lock.json'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $lock) | Out-Null
        Set-Content -LiteralPath $lock -Value @'
{ "version": 2, "dependencies": {
  "net11.0": {
    "PrismAI.Gateway": { "type": "Direct", "resolved": "1.0.0-alpha.1" },
    "Npgsql": { "type": "Transitive", "resolved": "10.0.0" },
    "PrismRag.SharedKernel": { "type": "Project" }
  },
  "net11.0/linux-x64": {
    "PrismAI.Gateway": { "type": "Direct", "resolved": "1.0.0-alpha.1" }
  } } }
'@
        $adapter = Join-Path $TestDrive 'PrismRag.Plugins.Parsing.MarkItDown/packages.lock.json'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $adapter) | Out-Null
        Set-Content -LiteralPath $adapter -Value '{ "version": 2, "dependencies": { "net11.0": { "Microsoft.Extensions.DataIngestion.MarkItDown": { "type": "Direct", "resolved": "11.1.0-preview.1" } } } }'

        $found = @(Get-PreReleaseDependency -LockFiles @($lock, $adapter) -AllowedProjects @('PrismRag.Plugins.Parsing.MarkItDown'))

        $found.Count | Should -Be 2
        $found[0].Project | Should -Be 'PrismRag.Knowledge'
        $found[0].Package | Should -Be 'PrismAI.Gateway'
        $found[0].Allowed | Should -BeFalse
        $found[1].Allowed | Should -BeTrue
    }
}

Describe 'Find-BrokenLink' {
    It 'names the relative links that resolve to nothing, and leaves the web, mail and anchors alone' {
        $folder = Join-Path $TestDrive 'docs'
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        Set-Content -LiteralPath (Join-Path $folder 'there.md') -Value '# There'
        $page = Join-Path $folder 'page.md'
        Set-Content -LiteralPath $page -Value '[a](there.md) [b](there.md#part) [c](missing.md) [d](https://example.com/x.md) [e](mailto:x@example.com) [f](#top)'

        @(Find-BrokenLink -Documents @(Get-Item -LiteralPath $page)) | Should -Be @("${page}: missing.md")
    }
}

Describe 'release-check' {
    It 'names no test class, project or folder that left with the context layer''s carve-out' {
        foreach ($gone in 'NodeReferenceDocTests', 'TraceabilityTests', 'FrameworkProbe', 'SandboxEscapeTests', 'JourneyJ2Tests', 'AgenticEvaluation') {
            $releaseCheck | Should -Not -Match "\b$gone\b" -Because "$gone is gone"
        }
        $releaseCheck | Should -Not -Match "Join-Path \`$repository '(product|implementation)'" -Because 'the design lives in products/Prism-RAG/design'
    }

    It 'names only test classes that exist and files that are in the tree' {
        $classes = @(Get-TestClassName -SolutionRoot $solutionRoot)
        $block = [regex]::Match($releaseCheck, '(?s)\$criteria = \[ordered\]@\{(.*?)\r?\n\}').Groups[1].Value
        $block | Should -Not -BeNullOrEmpty

        foreach ($list in [regex]::Matches($block, "Tests = @\(([^)]*)\)")) {
            foreach ($class in [regex]::Matches($list.Groups[1].Value, "'([^']+)'")) {
                $classes | Should -Contain $class.Groups[1].Value
            }
        }
        foreach ($list in [regex]::Matches($block, "Files = @\(([^)]*)\)")) {
            foreach ($file in [regex]::Matches($list.Groups[1].Value, "'([^']+)'")) {
                Test-Path -LiteralPath (Join-Path $solutionRoot $file.Groups[1].Value) | Should -BeTrue -Because $file.Groups[1].Value
            }
        }
    }
}
