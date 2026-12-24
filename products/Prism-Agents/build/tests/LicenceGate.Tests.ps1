# Pester 3 tests of the licence gate (build/scripts/Gates.psm1). Run: Invoke-Pester build/tests
Import-Module (Join-Path $PSScriptRoot '../scripts/Gates.psm1') -Force

Describe 'Test-Licences' {
    $allowed = @('Apache-2.0', 'MIT', 'BSD-3-Clause')

    It 'passes an allowed licence' {
        @(Test-Licences -Packages @([pscustomobject]@{ Id = 'A'; Version = '1.0.0'; Licence = 'MIT' }) -Allowed $allowed).Count | Should Be 0
    }

    It 'fails an unknown licence and names the package' {
        $bad = @(Test-Licences -Packages @([pscustomobject]@{ Id = 'Copyleft.Lib'; Version = '2.1.0'; Licence = 'GPL-3.0-only' }) -Allowed $allowed)
        $bad | Should Be 'Copyleft.Lib 2.1.0: GPL-3.0-only'
    }

    It 'fails a package with no licence metadata' {
        $bad = @(Test-Licences -Packages @([pscustomobject]@{ Id = 'Mystery'; Version = '0.1.0'; Licence = $null }) -Allowed $allowed)
        $bad | Should Be 'Mystery 0.1.0: no licence metadata'
    }

    It 'passes a test-only package used by tests only, and fails it in a source project' {
        $testOnly = [pscustomobject]@{ Id = 'Collector'; Version = '1.0.0'; Licence = 'LicenseRef-Proprietary'; Projects = @('tests/X.Tests/X.Tests.csproj') }
        @(Test-Licences -Packages @($testOnly) -Allowed $allowed -TestOnly 'Collector').Count | Should Be 0
        $shipped = [pscustomobject]@{ Id = 'Collector'; Version = '1.0.0'; Licence = 'LicenseRef-Proprietary'; Projects = @('src/X/X.csproj') }
        @(Test-Licences -Packages @($shipped) -Allowed $allowed -TestOnly 'Collector')[0] | Should Match 'allowed in test projects only, but used by X.csproj'
    }
}

Describe 'Get-LicenceFromText' {
    It 'recognises the common licences' {
        Get-LicenceFromText 'Permission is hereby granted, free of charge, to any person' | Should Be 'MIT'
        Get-LicenceFromText 'Apache License Version 2.0, January 2004' | Should Be 'Apache-2.0'
        Get-LicenceFromText 'MICROSOFT SOFTWARE LICENSE TERMS' | Should Be 'LicenseRef-Microsoft-Software-License-Terms'
        Get-LicenceFromText 'something else' | Should Be $null
    }
}
