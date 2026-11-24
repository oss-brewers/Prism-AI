# Helpers shared by the target scripts. Dot-sourced by build.ps1 and by each target.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

<#
    Runs a native command and throws when it exits with a non-zero code, so that a failing step stops the target.
    Usage: Invoke-Tool dotnet build PrismRag.slnx --no-restore
#>
function Invoke-Tool {
    $command = $args[0]
    $arguments = @($args | Select-Object -Skip 1)
    Write-Host "> $command $($arguments -join ' ')" -ForegroundColor DarkGray

    # Resolve to the executable, never to a PowerShell wrapper script. On Windows "npm" would otherwise
    # resolve to npm.ps1, which re-reads the calling line and so breaks when arguments are passed as an array.
    $executable = Get-Command -Name $command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $executable) { throw "'$command' was not found on the PATH." }

    & $executable.Source @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "'$command $($arguments -join ' ')' exited with code $LASTEXITCODE."
    }
}

<#
    Runs another target. A target that is in the plan but has no script yet fails with the work package that delivers it.
#>
function Invoke-Target {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][hashtable]$Context
    )

    $script = Join-Path $PSScriptRoot "$Name.ps1"
    if (-not (Test-Path -LiteralPath $script)) {
        $from = if ($Context.Targets.Contains($Name)) { $Context.Targets[$Name].From } else { 'a later work package' }
        throw "The target '$Name' is not implemented yet. It arrives with $from."
    }

    $global:LASTEXITCODE = 0
    & $script -Context $Context
    if ($LASTEXITCODE -ne 0) {
        throw "The target '$Name' failed with exit code $LASTEXITCODE."
    }
}

function Test-TargetAvailable([string]$Name) {
    return Test-Path -LiteralPath (Join-Path $PSScriptRoot "$Name.ps1")
}

<# Returns a copy of the context with some values replaced, for a target that calls another with different switches. #>
function Copy-Context([hashtable]$Context, [hashtable]$Overrides) {
    $copy = $Context.Clone()
    foreach ($key in $Overrides.Keys) { $copy[$key] = $Overrides[$key] }
    return $copy
}

<# Finds a test project file by project name. #>
function Resolve-TestProject([hashtable]$Context, [string]$Name) {
    $path = Join-Path $Context.SolutionRoot "tests/$Name/$Name.csproj"
    if (-not (Test-Path -LiteralPath $path)) { throw "There is no test project '$Name' under tests/." }
    return $path
}
