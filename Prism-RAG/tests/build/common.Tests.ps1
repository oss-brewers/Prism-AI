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
