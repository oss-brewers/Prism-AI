# Restores NuGet packages, local tools and npm packages.
# By default nothing may change: the lock files decide. -Update re-resolves and rewrites them.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

if ($Context.Update) {
    Write-Step 'Re-resolving NuGet packages and rewriting packages.lock.json'
    Invoke-Tool dotnet restore $Context.Solution --force-evaluate

    Write-Step 'Re-resolving npm packages and rewriting package-lock.json'
    Invoke-Tool npm install --no-fund --no-audit
}
else {
    Write-Step 'Restoring NuGet packages (locked mode)'
    # LockedRestore turns on locked mode for every project that has a lock file (see Directory.Build.props).
    Invoke-Tool dotnet restore $Context.Solution '-p:LockedRestore=true'

    Write-Step 'Installing npm packages from package-lock.json'
    Invoke-Tool npm ci --no-fund --no-audit
}

Write-Step 'Restoring local tools'
Invoke-Tool dotnet tool restore
