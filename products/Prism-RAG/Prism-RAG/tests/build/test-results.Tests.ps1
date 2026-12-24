BeforeAll {
    . (Join-Path $PSScriptRoot '../../build/targets/_common.ps1')
}

Describe 'Clearing the results of a test tier' {
    It 'removes reports at any depth and the run folders they leave empty, and keeps everything else' {
        $root = Join-Path $TestDrive 'unit'
        $nested = Join-Path $root 'user_MACHINE_2026-11-25_01_50_24/In/MACHINE'
        New-Item -ItemType Directory -Force $nested | Out-Null
        Set-Content (Join-Path $root 'a.cobertura.xml') 'x'
        Set-Content (Join-Path $root 'a.trx') 'x'
        Set-Content (Join-Path $nested 'b.cobertura.xml') 'x'
        Set-Content (Join-Path $root 'notes.txt') 'kept'
        $kept = Join-Path $root 'other/keep.log'
        New-Item -ItemType Directory -Force (Split-Path $kept) | Out-Null
        Set-Content $kept 'kept'

        Clear-TestResults $root

        @(Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Name -like '*.cobertura.xml' -or $_.Extension -eq '.trx' }).Count | Should -Be 0
        Test-Path (Join-Path $root 'user_MACHINE_2026-11-25_01_50_24') | Should -BeFalse
        Test-Path (Join-Path $root 'notes.txt') | Should -BeTrue
        Test-Path $kept | Should -BeTrue
    }

    It 'does nothing for a folder that does not exist' {
        { Clear-TestResults (Join-Path $TestDrive 'missing') } | Should -Not -Throw
    }
}