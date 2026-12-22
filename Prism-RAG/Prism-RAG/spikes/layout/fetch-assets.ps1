#requires -Version 7
<#
.SYNOPSIS
    Downloads the models of every pack manifest and the fonts of the page generator, and checks each file
    against the SHA-256 the manifest gives. Nothing it downloads is committed: .assets/ is ignored.
#>
[CmdletBinding()]
param(
    # Only the packs whose id matches; all of them when omitted.
    [string] $Pack = '*'
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '.assets'
$files = [System.Collections.Generic.Dictionary[string, object]]::new()

foreach ($manifest in Get-ChildItem (Join-Path $PSScriptRoot 'packs') -Filter '*.json') {
    $content = Get-Content -Raw $manifest.FullName | ConvertFrom-Json
    if ($content.id -notlike $Pack) { continue }
    $entries = @($content.layout.model, $content.textDetection.model, $content.tableStructure.model)
    foreach ($recognition in $content.textRecognition) {
        $entries += $recognition.model
        if ($recognition.dictionary) { $entries += $recognition.dictionary }
    }
    foreach ($entry in $entries) { $files["models/$($entry.file)"] = $entry }
}

foreach ($font in Get-Content -Raw (Join-Path $PSScriptRoot 'fonts.json') | ConvertFrom-Json) {
    $files["fonts/$($font.file)"] = $font
}

$failed = 0
foreach ($path in $files.Keys | Sort-Object) {
    $entry = $files[$path]
    $target = Join-Path $root $path
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    if (-not (Test-Path $target)) {
        Write-Host "fetch  $path"
        curl.exe -sSL --fail --retry 3 -o $target $entry.source
        if ($LASTEXITCODE -ne 0) { Write-Host "FAILED $path"; $failed++; continue }
    }
    $actual = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $entry.sha256) {
        Write-Host "WRONG  $path is $actual, expected $($entry.sha256)"
        $failed++
    }
    else {
        Write-Host ("ok     {0}  ({1:N1} MB, {2})" -f $path, ((Get-Item $target).Length / 1MB), $entry.licence)
    }
}

if ($failed -gt 0) { throw "$failed file(s) could not be fetched or did not match their checksum." }
