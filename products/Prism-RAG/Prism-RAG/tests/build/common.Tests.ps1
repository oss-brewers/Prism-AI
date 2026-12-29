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
    BeforeEach { $saved = $env:PRISM_RAG_TEST_MODULES }
    AfterEach { $env:PRISM_RAG_TEST_MODULES = $saved }

    It 'limits the test projects that run together when PRISM_RAG_TEST_MODULES is set' {
        # D-R1-62: the unit tests built their own arguments and ignored the limit, so the pipeline's runner still
        # started every unit test host at once.
        $env:PRISM_RAG_TEST_MODULES = '4'

        Get-TestModuleArguments | Should -Be @('--max-parallel-test-modules', '4')
    }

    It 'adds nothing when PRISM_RAG_TEST_MODULES is unset' {
        $env:PRISM_RAG_TEST_MODULES = $null

        @(Get-TestModuleArguments).Count | Should -Be 0
    }

    It 'is used by the unit tests and by every other tier' {
        foreach ($script in 'test-unit.ps1', '_common.ps1') {
            Get-Content -Raw (Join-Path $PSScriptRoot "../../build/targets/$script") | Should -Match 'Get-TestModuleArguments\)'
        }
    }
}

Describe 'Get-CoverageArguments' {
    It 'keeps the collector from rewriting assemblies before the test host starts' {
        # D-R1-65: rewriting PrismRag.Api.dll took minutes, and the platform gave up waiting for the test host.
        $arguments = @(Get-CoverageArguments @{ SolutionRoot = (Join-Path $PSScriptRoot '../..') })

        $settings = [xml](Get-Content -Raw $arguments[$arguments.IndexOf('--coverage-settings') + 1])
        $settings.Configuration.CodeCoverage.EnableStaticManagedInstrumentation | Should -Be 'False'
    }

    It 'is used by the unit tests and by every other tier' {
        foreach ($script in 'test-unit.ps1', '_common.ps1') {
            Get-Content -Raw (Join-Path $PSScriptRoot "../../build/targets/$script") | Should -Match '@\(Get-CoverageArguments \$Context\)'
        }
    }
}

Describe 'Get-TierFilterArguments' {
    It 'selects a tier by its category' {
        Get-TierFilterArguments 'E2E' | Should -Be @('--filter-trait', 'Category=E2E')
    }

    It 'asks for both traits in one query for the smoke subset' {
        # D-R1-70: a second --filter-trait is an alternative, not a condition, so -Smoke ran the whole tier.
        Get-TierFilterArguments 'E2E' -Smoke | Should -Be @('--filter-query', '/[(Category=E2E)&(Smoke=true)]')
    }

    It 'is used by the tiers, and the end-to-end target passes -Smoke on' {
        Get-Content -Raw (Join-Path $PSScriptRoot '../../build/targets/_common.ps1') | Should -Match 'Get-TierFilterArguments \$Tier -Smoke:\$Smoke'
        Get-Content -Raw (Join-Path $PSScriptRoot '../../build/targets/test-e2e.ps1') | Should -Match '-Smoke:\(\[bool\]\$Context\.Smoke\)'
    }
}

Describe 'Get-TestHostCrashes' {
    BeforeAll {
        # Shaped on the output of the pipeline run of 2026-12-13 that lost 26 projects this way (D-R1-65).
        $esc = [char]27
        $crash = @(
            "$esc[m/runner/tests/PrismRag.Adapters.Tests/bin/Release/net10.0/PrismRag.Adapters.Tests.dll (net10.0|x64) $esc[31mfailed$esc[m $esc[90m(7s 194ms)$esc[m",
            'Exit code: 134',
            '  Error output: Unhandled exception. System.TimeoutException: The operation has timed out.',
            '     at Microsoft.Testing.Platform.Helpers.TaskExtensions.TimeoutAfterAsync(Task task, TimeSpan timeout)',
            '     at Microsoft.Testing.Extensions.TrxReport.Abstractions.TrxProcessLifetimeHandler.OnTestHostProcessStartedAsync(ITestHostProcessInformation info, CancellationToken token)',
            '     at Microsoft.Testing.Platform.Hosts.TestHostControllersTestHost.InternalRunAsync(CancellationToken cancellationToken)',
            '  CNamedPipe::Read - Read from named pipe failed when fetching message size: 0x%08X: Connection reset by peer'
        )
        $zeroRan = @(
            '/runner/tests/PrismRag.Ingestion.Tests/bin/Release/net10.0/PrismRag.Ingestion.Tests.dll (net10.0|x64) Zero tests ran (7s 668ms)',
            'Exit code: 134',
            '  Error output: Unhandled exception. System.TimeoutException: The operation has timed out.',
            '     at Microsoft.Testing.Platform.Hosts.TestHostControllersTestHost.InternalRunAsync(CancellationToken cancellationToken)'
        )
        $testFailure = @(
            '/runner/tests/PrismRag.Memory.Tests/bin/Release/net10.0/PrismRag.Memory.Tests.dll (net10.0|x64) failed with 1 error(s) (4s 575ms)',
            'Exit code: 2'
        )
        $otherCrash = @(
            '/runner/tests/PrismRag.Models.Tests/bin/Release/net10.0/PrismRag.Models.Tests.dll (net10.0|x64) failed (5s 516ms)',
            'Exit code: 134',
            '  Error output: Unhandled exception. System.InvalidOperationException: Something else.'
        )
        $passed = @('/runner/tests/PrismRag.Retrieval.Tests/bin/Release/net10.0/PrismRag.Retrieval.Tests.dll (net10.0|x64) passed (12s)')
        # Shaped on the run of 2026-12-14: the project ran its tests, then the controller failed disposing of the
        # report extension's pipe.
        $disposeCrash = @(
            '/runner/tests/PrismRag.Knowledge.Tests/bin/Release/net10.0/PrismRag.Knowledge.Tests.dll (net10.0|x64) failed (5m 07s 979ms)',
            'Exit code: 134',
            '  Standard output: [testcontainers.org 00:00:00.36] Connected to Docker:',
            '  info: PrismRag.Infrastructure.Hosting.GracefulShutdown[1]',
            "  Error output: Unhandled exception. System.InvalidOperationException: Method 'InternalLoopAsync' did not exit successfully",
            '     at Microsoft.Testing.Platform.IPC.NamedPipeServer.DisposeAsync()',
            '     at Microsoft.Testing.Extensions.TrxReport.Abstractions.TrxProcessLifetimeHandler.DisposeAsync()',
            '     at Microsoft.Testing.Platform.Hosts.TestHostControllersTestHost.DisposeServicesAsync(List`1 alreadyDisposed)'
        )
        # Shaped on the component tier of the run on 0174b61: the same failure, surfacing where the report extension
        # was disposed of after a cancellation, so that the stack does not name the controller's host.
        $disposeCrashOutsideHost = @(
            '/runner/tests/PrismRag.Knowledge.Tests/bin/Release/net10.0/PrismRag.Knowledge.Tests.dll (net10.0|x64) failed (5m 08s 148ms)',
            'Exit code: 134',
            "  Error output: Unhandled exception. System.InvalidOperationException: Method 'InternalLoopAsync' did not exit successfully",
            '     at Microsoft.Testing.Platform.IPC.NamedPipeServer.DisposeAsync()',
            '     at Microsoft.Testing.Platform.Helpers.DisposeHelper.DisposeAsync(Object obj)',
            '     at Microsoft.Testing.Extensions.TrxReport.Abstractions.TrxProcessLifetimeHandler.DisposeAsync()',
            '     at Microsoft.Testing.Platform.Helpers.TaskExtensions.<>c.<<WithCancellationAsync>b__2_0>d.MoveNext()',
            '  --- End of stack trace from previous location ---',
            '     at Microsoft.Testing.Platform.Hosts.CommonHost.RunAsync()'
        )
    }

    It 'finds a project whose controller crashed on the connection timeout' {
        $lines = $passed + $crash + @('Running tests from /runner/tests/PrismRag.Channels.Tests/bin/Release/net10.0/PrismRag.Channels.Tests.dll (net10.0|x64)') + $zeroRan

        Get-TestHostCrashes $lines | Should -Be @(
            '/runner/tests/PrismRag.Adapters.Tests/bin/Release/net10.0/PrismRag.Adapters.Tests.dll',
            '/runner/tests/PrismRag.Ingestion.Tests/bin/Release/net10.0/PrismRag.Ingestion.Tests.dll')
    }

    It 'finds a project whose controller crashed after its tests ran' {
        Get-TestHostCrashes ($disposeCrash + $passed) | Should -Be @(
            '/runner/tests/PrismRag.Knowledge.Tests/bin/Release/net10.0/PrismRag.Knowledge.Tests.dll')
    }

    It 'finds a project whose controller crashed disposing of the report extension outside its host' {
        Get-TestHostCrashes ($passed + $disposeCrashOutsideHost) | Should -Be @(
            '/runner/tests/PrismRag.Knowledge.Tests/bin/Release/net10.0/PrismRag.Knowledge.Tests.dll')
    }

    It 'leaves out a project that failed a test or crashed for another reason' {
        @(Get-TestHostCrashes ($testFailure + $otherCrash + $passed)).Count | Should -Be 0
    }

    It 'lists each project once although the summary repeats it' {
        $lines = $crash + @('Test run summary: Failed!', '  error: 1') + $crash[0]

        @(Get-TestHostCrashes $lines).Count | Should -Be 1
    }
}

Describe 'Get-TestRunCounts' {
    It 'reads the failed tests and the errored projects from the summary' {
        $esc = [char]27
        $lines = @("$esc[31mTest run summary: Failed!", "$esc[31m  error: 26", "$esc[m", '  total: 3687', '  failed: 0', '  succeeded: 3687')

        $counts = Get-TestRunCounts $lines

        $counts.Failed | Should -Be 0
        $counts.Errors | Should -Be 26
    }
}

Describe 'Invoke-SolutionTests' {
    It 'runs the tests of every tier, the unit tests included' {
        # D-R1-65: a whole-solution run goes through it, so that a project lost to the connection timeout runs again.
        foreach ($script in 'test-unit.ps1', '_common.ps1') {
            Get-Content -Raw (Join-Path $PSScriptRoot "../../build/targets/$script") | Should -Match 'Invoke-SolutionTests -Context'
        }
        Get-Content -Raw (Join-Path $PSScriptRoot '../../build/targets/_common.ps1') | Should -Not -Match 'Invoke-Tool dotnet test --solution'
    }
}

Describe 'Invoke-ToolPatiently' {
    It 'tries a command again until it succeeds' {
        $script:calls = 0
        Mock Invoke-Tool { $script:calls++; if ($script:calls -lt 3) { throw 'the network was away' } }

        Invoke-ToolPatiently -Command @('docker', 'build', '.') -PauseSeconds 0

        Should -Invoke Invoke-Tool -Times 3 -Exactly
    }

    It 'gives up after the last attempt, with its failure' {
        Mock Invoke-Tool { throw 'the network was away' }

        { Invoke-ToolPatiently -Command @('docker', 'build', '.') -Attempts 2 -PauseSeconds 0 } | Should -Throw 'the network was away'
        Should -Invoke Invoke-Tool -Times 2 -Exactly
    }

    It 'passes the command on as it was given' {
        Mock Invoke-Tool { $script:given = $args }

        Invoke-ToolPatiently -Command (@('docker', 'build') + @('--tag', 'a:1', '--tag', 'b:2') + 'folder') -PauseSeconds 0

        $script:given | Should -Be @('docker', 'build', '--tag', 'a:1', '--tag', 'b:2', 'folder')
    }
}
