BeforeAll {
    . (Join-Path $PSScriptRoot '../../build/targets/_common.ps1')
}

Describe 'Invoke-Tool' {
    It 'passes a quoted -- separator on to the tool' {
        # Node rejects an option it does not know unless the separator ends its own options first.
        $output = Invoke-Tool node -e 'process.stdout.write(JSON.stringify(process.argv.slice(1)))' '--' '--coverage' 6>$null

        $output | Should -Be '["--coverage"]'
    }

    It 'fails with the exit code of the tool' {
        { Invoke-Tool node -e 'process.exit(3)' 6>$null } | Should -Throw '*exited with code 3*'
    }
}

Describe 'Get-TestModuleArguments' {
    BeforeEach { $saved = $env:PRISMRAG_TEST_MODULES }
    AfterEach { $env:PRISMRAG_TEST_MODULES = $saved }

    It 'limits the test projects that run together when PRISMRAG_TEST_MODULES is set' {
        # D-R1-62: the unit tests built their own arguments and ignored the limit, so the pipeline's runner still
        # started every unit test host at once.
        $env:PRISMRAG_TEST_MODULES = '4'

        Get-TestModuleArguments | Should -Be @('--max-parallel-test-modules', '4')
    }

    It 'adds nothing when PRISMRAG_TEST_MODULES is unset' {
        $env:PRISMRAG_TEST_MODULES = $null

        @(Get-TestModuleArguments).Count | Should -Be 0
    }

    It 'is used by the unit tests and by every other tier' {
        foreach ($script in 'test-unit.ps1', '_common.ps1') {
            Get-Content -Raw (Join-Path $PSScriptRoot "../../build/targets/$script") | Should -Match 'Get-TestModuleArguments\)'
        }
    }
}
