# Pester 3 tests of the status gate and the documentation check (build/scripts/Gates.psm1). Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Gates.psm1') -Force

Describe 'Test-StatusRows' {
    It 'fails a work package missing from STATUS.md' {
        New-Item -ItemType Directory "$TestDrive/impl" -Force | Out-Null
        Set-Content "$TestDrive/impl/01-phase-0-foundations.md" "### WP-0.1 - One`n### WP-0.2 - Two"
        Set-Content "$TestDrive/impl/10-phase-9-release.md" "### WP-9.1 - Nine"
        Set-Content "$TestDrive/impl/STATUS.md" "| 0.1 | One | S | - | Done |`n| 9.1 | Nine | S | - | Not started |"
        @(Test-StatusRows -StatusPath "$TestDrive/impl/STATUS.md" -ImplementationDirectory "$TestDrive/impl") | Should Be 'WP-0.2 has no row with a status in STATUS.md'
    }

    It 'fails a row with no recognised status' {
        Set-Content "$TestDrive/impl/STATUS.md" "| 0.1 | One | S | - | Done |`n| 0.2 | Two | M | 0.1 | Maybe |`n| 9.1 | Nine | S | - | In review |"
        @(Test-StatusRows -StatusPath "$TestDrive/impl/STATUS.md" -ImplementationDirectory "$TestDrive/impl") | Should Be 'WP-0.2 has no row with a status in STATUS.md'
    }
}

Describe 'Test-MatrixRows' {
    It 'fails a requirement with no row in the matrix' {
        Set-Content "$TestDrive/req.md" "| PLT-1 | text | Must |`n| NFR-MNT-3 | text | Must |`n| EXT-9 | text | Could |"
        Set-Content "$TestDrive/matrix.md" "| PLT-1 | Must | WP-1.12 | ``SomeTests`` |`n| NFR-MNT-3 | Must | WP-0.1 | ``BuildSmokeTests`` |"
        @(Test-MatrixRows -RequirementsPath "$TestDrive/req.md" -MatrixPath "$TestDrive/matrix.md") | Should Be 'EXT-9 has no row in the traceability matrix'
    }

    It 'reads the proving tests and other verifications of a row' {
        Set-Content "$TestDrive/m2.md" "| EXT-5 | Must | WP-0.2 | Gate: the public-API baseline |`n| PLT-8 | Should | WP-0.5 | ``FrameworkProbeTests`` |"
        $rows = @(Get-ProvingTests -MatrixPath "$TestDrive/m2.md")
        $rows[0].Other | Should Be 'Gate: the public-API baseline'
        $rows[1].Tests | Should Be 'FrameworkProbeTests'
    }
}

Describe 'Test-MarkdownDocuments' {
    It 'fails a link that points at nothing and a fence that is never closed' {
        Set-Content "$TestDrive/ok.md" 'x'
        Set-Content "$TestDrive/doc.md" "See [ok](ok.md), [web](https://example.com), [anchor](#a), ``[code](nowhere.md)``.`nBroken [here](missing.md#x).`n``````cs`nvar a = 1;"
        $problems = @(Test-MarkdownDocuments -Files "$TestDrive/doc.md")
        $problems.Count | Should Be 2
        $problems[0] | Should Match "doc\.md:2: the link 'missing\.md#x' points at nothing"
        $problems[1] | Should Match 'doc\.md:3: the code fence opened here is never closed'
    }
}
