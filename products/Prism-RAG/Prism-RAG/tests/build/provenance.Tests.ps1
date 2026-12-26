BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/Provenance.psm1') -Force
    $settings = Get-Content -Raw (Join-Path $PSScriptRoot '../../build/provenance.json') | ConvertFrom-Json

    # Sixty words of prose, as a prompt or a document would have them.
    $script:prose = (1..60 | ForEach-Object { "word$_" }) -join ' '
    $script:longLine = '        var combined = FirstScore * Weight + SecondScore * (1 - Weight); // the blend'

    function New-Index {
        $index = New-ProvenanceIndex -Window 12 -MinimumLineLength 50
        $index.Add('ref/prompt.md', "# A prompt`n`n$script:prose`n")
        $index.Add('ref/score.py', "def blend():`n$script:longLine`n    return x`n")
        return $index
    }
}

Describe 'Get-RepositoryOwner' {
    It 'reads the owner of <Url>' -ForEach @(
        @{ Url = 'https://github.com/microsoft/agent-framework.git'; Owner = 'microsoft' },
        @{ Url = 'git@github.com:oss-brewers/Prism-Workflow.git'; Owner = 'oss-brewers' },
        @{ Url = 'https://gitlab.example.com/Someone-Else/thing'; Owner = 'someone-else' }) {
        Get-RepositoryOwner $Url | Should -Be $Owner
    }
}

Describe 'Find-ReferenceClone' {
    BeforeAll {
        function New-Clone([string]$Root, [string]$Name, [string]$Url) {
            $folder = Join-Path $Root $Name
            New-Item -ItemType Directory -Force -Path $folder | Out-Null
            git -C $folder init --quiet
            git -C $folder remote add origin $Url
        }
    }

    It 'takes the clone whose remote is neither the framework''s nor the owner''s organisation''s' {
        $root = Join-Path $TestDrive 'one'
        New-Clone $root 'framework' 'https://github.com/microsoft/agent-framework.git'
        New-Clone $root 'prism-workflow' 'https://github.com/oss-brewers/Prism-Workflow.git'
        New-Clone $root 'other' 'https://github.com/someone-else/product.git'

        Find-ReferenceClone -Root $root | Should -Be (Join-Path $root 'other')
    }

    It 'finds nothing without such a clone, and refuses to guess between two' {
        $root = Join-Path $TestDrive 'two'
        New-Clone $root 'framework' 'https://github.com/microsoft/agent-framework.git'
        Find-ReferenceClone -Root $root | Should -BeNullOrEmpty
        Find-ReferenceClone -Root (Join-Path $TestDrive 'nowhere') | Should -BeNullOrEmpty

        New-Clone $root 'a' 'https://github.com/someone/a.git'
        New-Clone $root 'b' 'https://github.com/someone-else/b.git'
        { Find-ReferenceClone -Root $root } | Should -Throw '*More than one clone*PRISM_RAG_REFERENCE_PATH*'
    }

    It 'looks in each folder in turn and takes the clone from the first that holds one' {
        $inside = Join-Path $TestDrive 'inside'
        $beside = Join-Path $TestDrive 'beside'
        New-Clone $inside 'framework' 'https://github.com/microsoft/agent-framework.git'
        New-Clone $beside 'other' 'https://github.com/someone-else/product.git'

        Find-ReferenceClone -Root (Join-Path $TestDrive 'missing'), $inside, $beside | Should -Be (Join-Path $beside 'other')

        New-Clone $inside 'own' 'https://github.com/someone/own.git'
        Find-ReferenceClone -Root $inside, $beside | Should -Be (Join-Path $inside 'own')
    }
}

Describe 'Get-ProvenanceMatch' {
    It 'finds a copied passage whatever its line breaks, indentation, punctuation and case' {
        $words = $script:prose -split ' '
        $rewrapped = "/// <summary>`n///   " + (($words[0..29] -join ' ').ToUpperInvariant()) + ",`n///   " + ($words[30..59] -join '; ') + ".`n/// </summary>"

        $found = @(Get-ProvenanceMatch -Index (New-Index) -Path 'Prism-RAG/src/A.cs' -Text $rewrapped)

        $found.Count | Should -Be 1
        $found[0].Kind | Should -Be 'passage'
        $found[0].Words | Should -Be 60
        $found[0].Line, $found[0].EndLine | Should -Be 2, 3
        $found[0].Source | Should -Be 'ref/prompt.md:3'
        $found[0].Accepted | Should -BeNullOrEmpty
    }

    It 'leaves out a shared run of fewer than 40 words' {
        $text = 'unrelated words first ' + ((($script:prose -split ' ')[10..48]) -join ' ') + ' and then others'

        Get-ProvenanceMatch -Index (New-Index) -Path 'x.md' -Text $text | Should -BeNullOrEmpty
    }

    It 'finds a long line that is the same once its spaces are evened out, and not a short one' {
        $text = "    var combined   =  FirstScore * Weight + SecondScore * (1 - Weight); // the blend`n    return x`n"

        $found = @(Get-ProvenanceMatch -Index (New-Index) -Path 'Prism-RAG/src/B.cs' -Text $text)

        $found.Count | Should -Be 1
        $found[0].Kind, $found[0].Line, $found[0].Source | Should -Be 'line', 1, 'ref/score.py:2'
    }

    It 'accepts a reviewed line by its text, a generic import by its pattern, and a passage by its file' {
        $index = New-ProvenanceIndex -Window 12 -MinimumLineLength 50
        $import = "import { QueryClient, QueryClientProvider } from '@tanstack/react-query';"
        $index.Add('ref/app.tsx', "$import`n$script:longLine`n$script:prose")
        $text = "$import`n$script:longLine`n$script:prose"
        $accepted = @([pscustomobject]@{ text = $script:longLine; reason = 'reviewed' })

        $found = @(Get-ProvenanceMatch -Index $index -Path 'Prism-RAG/build/targets/notices.ps1' -Text $text -AcceptedLines $accepted `
                -GenericLines @($settings.genericLines) -AcceptedPassages @($settings.acceptedPassages))

        ($found | Where-Object Line -EQ 1 | Where-Object Kind -EQ 'line').Accepted | Should -BeLike 'an import of names from a public package*'
        ($found | Where-Object Line -EQ 2 | Where-Object Kind -EQ 'line').Accepted | Should -Be 'reviewed'
        ($found | Where-Object Kind -EQ 'passage').Accepted | Should -BeLike '*licence*'
    }

    It 'does not take a relative import for a generic one' {
        # A module's own files are not a public package.
        $line = "import { helperOne, helperTwo, helperThree } from './copied-helpers';"
        $line | Should -Not -Match $settings.genericLines[0].pattern
    }
}

Describe 'Get-ProvenanceExclusion' {
    It 'leaves out <Path>' -ForEach @(@{ Path = 'Prism-RAG/package-lock.json' }, @{ Path = 'Prism-RAG/THIRD-PARTY-NOTICES.md' }) {
        Get-ProvenanceExclusion -Path $Path -Excluded @($settings.excludedPaths) | Should -Not -BeNullOrEmpty
    }

    It 'compares the code' {
        Get-ProvenanceExclusion -Path 'Prism-RAG/src/Modules/Retrieval/PrismRag.Retrieval/Ranking.cs' -Excluded @($settings.excludedPaths) | Should -BeNullOrEmpty
    }

    It 'gives a reason for every rule and every accepted match' {
        foreach ($rule in @($settings.excludedPaths) + @($settings.genericLines) + @($settings.acceptedLines) + @($settings.acceptedPassages)) {
            $rule.reason | Should -Not -BeNullOrEmpty
        }
    }
}

Describe 'provenance' {
    It 'passes, saying so, when there is no clone to compare with' {
        $saved = $env:PRISM_RAG_REFERENCE_PATH
        try {
            $env:PRISM_RAG_REFERENCE_PATH = Join-Path $TestDrive 'no-clone-here'
            $target = Join-Path $PSScriptRoot '../../build/targets/provenance.ps1'
            $context = @{ SolutionRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path; ArtifactsRoot = Join-Path $TestDrive 'artifacts' }

            $output = & $target -Context $context 6>&1 | Out-String

            $output | Should -Match 'nothing to compare with'
        }
        finally { $env:PRISM_RAG_REFERENCE_PATH = $saved }
    }
}
