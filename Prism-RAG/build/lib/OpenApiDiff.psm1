# Compares two OpenAPI descriptions and says which differences break existing clients.
#
# Breaking: a removed path or operation; a removed response property; a new required request property;
# a changed type; an enum that lost a value. Everything that only adds is reported as additive.

Set-StrictMode -Version Latest

$script:Methods = @('get', 'put', 'post', 'delete', 'patch', 'head', 'options', 'trace')

function Get-Entry($Table, [string]$Key) {
    if ($Table -is [System.Collections.IDictionary] -and $Table.Contains($Key)) { return $Table[$Key] }
    return $null
}

<# Follows "$ref": "#/components/schemas/Name" until it reaches a schema. #>
function Resolve-Schema($Schema, $Document, [int]$Depth = 0) {
    if ($Depth -gt 20 -or $Schema -isnot [System.Collections.IDictionary]) { return $Schema }
    $reference = Get-Entry $Schema '$ref'
    if ($reference -isnot [string] -or -not $reference.StartsWith('#/')) { return $Schema }

    $node = $Document
    foreach ($segment in $reference.Substring(2).Split('/')) {
        $node = Get-Entry $node ($segment.Replace('~1', '/').Replace('~0', '~'))
        if ($null -eq $node) { return $Schema }
    }
    return Resolve-Schema $node $Document ($Depth + 1)
}

function Get-TypeName($Schema) {
    $type = Get-Entry $Schema 'type'
    if ($null -eq $type) { return '' }
    $name = (@($type) | Sort-Object) -join '|'
    $format = Get-Entry $Schema 'format'
    if ($format) { return "$name($format)" }
    return $name
}

function Compare-Schema {
    param($Baseline, $Current, $BaselineDocument, $CurrentDocument, [string]$Where, [ValidateSet('request', 'response')][string]$Direction, [int]$Depth = 0)

    $changes = [System.Collections.Generic.List[object]]::new()
    $old = Resolve-Schema $Baseline $BaselineDocument
    $new = Resolve-Schema $Current $CurrentDocument
    if ($Depth -gt 12 -or $old -isnot [System.Collections.IDictionary] -or $new -isnot [System.Collections.IDictionary]) { return $changes.ToArray() }

    $oldType = Get-TypeName $old
    $newType = Get-TypeName $new
    if ($oldType -and $newType -and $oldType -ne $newType) {
        $changes.Add([pscustomobject]@{ Breaking = $true; Kind = 'changed type'; Where = $Where; Detail = "$oldType became $newType" })
        return $changes.ToArray()
    }

    $oldEnum = @(Get-Entry $old 'enum')
    $newEnum = @(Get-Entry $new 'enum')
    if ($null -ne (Get-Entry $old 'enum') -and $null -ne (Get-Entry $new 'enum')) {
        foreach ($value in $oldEnum) {
            if ($newEnum -notcontains $value) {
                $changes.Add([pscustomobject]@{ Breaking = $true; Kind = 'narrowed enum'; Where = $Where; Detail = "the value '$value' was removed" })
            }
        }
        foreach ($value in $newEnum) {
            if ($oldEnum -notcontains $value) {
                $changes.Add([pscustomobject]@{ Breaking = $false; Kind = 'widened enum'; Where = $Where; Detail = "the value '$value' was added" })
            }
        }
    }

    $oldProperties = Get-Entry $old 'properties'
    $newProperties = Get-Entry $new 'properties'
    if ($oldProperties -is [System.Collections.IDictionary] -or $newProperties -is [System.Collections.IDictionary]) {
        if ($oldProperties -isnot [System.Collections.IDictionary]) { $oldProperties = @{} }
        if ($newProperties -isnot [System.Collections.IDictionary]) { $newProperties = @{} }
        $oldRequired = @(Get-Entry $old 'required')
        $newRequired = @(Get-Entry $new 'required')

        foreach ($name in $oldProperties.Keys) {
            if (-not $newProperties.Contains($name)) {
                $changes.Add([pscustomobject]@{ Breaking = ($Direction -eq 'response'); Kind = 'removed property'; Where = "$Where.$name"; Detail = "the $Direction property was removed" })
                continue
            }
            foreach ($change in @(Compare-Schema $oldProperties[$name] $newProperties[$name] $BaselineDocument $CurrentDocument "$Where.$name" $Direction ($Depth + 1))) { $changes.Add($change) }
        }

        foreach ($name in $newProperties.Keys) {
            if ($oldProperties.Contains($name)) {
                if ($Direction -eq 'request' -and $newRequired -contains $name -and $oldRequired -notcontains $name) {
                    $changes.Add([pscustomobject]@{ Breaking = $true; Kind = 'new required property'; Where = "$Where.$name"; Detail = 'the request property became required' })
                }
                continue
            }
            $required = $Direction -eq 'request' -and $newRequired -contains $name
            $kind = if ($required) { 'new required property' } else { 'added property' }
            $changes.Add([pscustomobject]@{ Breaking = $required; Kind = $kind; Where = "$Where.$name"; Detail = "a $Direction property was added" })
        }
    }

    $oldItems = Get-Entry $old 'items'
    $newItems = Get-Entry $new 'items'
    if ($null -ne $oldItems -and $null -ne $newItems) {
        foreach ($change in @(Compare-Schema $oldItems $newItems $BaselineDocument $CurrentDocument "$Where[]" $Direction ($Depth + 1))) { $changes.Add($change) }
    }

    return $changes.ToArray()
}

function Get-JsonSchema($Content) {
    $content = Get-Entry $Content 'content'
    if ($content -isnot [System.Collections.IDictionary]) { return $null }
    foreach ($mediaType in $content.Keys) {
        $schema = Get-Entry $content[$mediaType] 'schema'
        if ($null -ne $schema) { return $schema }
    }
    return $null
}

<# Every difference between two OpenAPI documents (as hashtables), each marked breaking or not. #>
function Compare-OpenApiDocument {
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Baseline, [Parameter(Mandatory)][System.Collections.IDictionary]$Current)

    $changes = [System.Collections.Generic.List[object]]::new()
    $oldPaths = Get-Entry $Baseline 'paths'
    $newPaths = Get-Entry $Current 'paths'
    if ($oldPaths -isnot [System.Collections.IDictionary]) { $oldPaths = @{} }
    if ($newPaths -isnot [System.Collections.IDictionary]) { $newPaths = @{} }

    foreach ($path in $oldPaths.Keys) {
        if (-not $newPaths.Contains($path)) {
            $changes.Add([pscustomobject]@{ Breaking = $true; Kind = 'removed path'; Where = $path; Detail = 'the path was removed' })
            continue
        }

        foreach ($method in $script:Methods) {
            $oldOperation = Get-Entry $oldPaths[$path] $method
            $newOperation = Get-Entry $newPaths[$path] $method
            if ($null -eq $oldOperation) { continue }
            $where = "$($method.ToUpperInvariant()) $path"
            if ($null -eq $newOperation) {
                $changes.Add([pscustomobject]@{ Breaking = $true; Kind = 'removed operation'; Where = $where; Detail = 'the operation was removed' })
                continue
            }

            $oldRequest = Get-JsonSchema (Get-Entry $oldOperation 'requestBody')
            $newRequest = Get-JsonSchema (Get-Entry $newOperation 'requestBody')
            if ($null -ne $oldRequest -and $null -ne $newRequest) {
                foreach ($change in @(Compare-Schema $oldRequest $newRequest $Baseline $Current "$where request" 'request')) { $changes.Add($change) }
            }

            $oldResponses = Get-Entry $oldOperation 'responses'
            $newResponses = Get-Entry $newOperation 'responses'
            if ($oldResponses -is [System.Collections.IDictionary] -and $newResponses -is [System.Collections.IDictionary]) {
                foreach ($status in $oldResponses.Keys) {
                    if (-not $newResponses.Contains($status)) { continue }
                    $oldResponse = Get-JsonSchema $oldResponses[$status]
                    $newResponse = Get-JsonSchema $newResponses[$status]
                    if ($null -ne $oldResponse -and $null -ne $newResponse) {
                        foreach ($change in @(Compare-Schema $oldResponse $newResponse $Baseline $Current "$where response $status" 'response')) { $changes.Add($change) }
                    }
                }
            }
        }
    }

    foreach ($path in $newPaths.Keys) {
        if (-not $oldPaths.Contains($path)) {
            $changes.Add([pscustomobject]@{ Breaking = $false; Kind = 'added path'; Where = $path; Detail = 'the path was added' })
            continue
        }
        foreach ($method in $script:Methods) {
            if ($null -eq (Get-Entry $oldPaths[$path] $method) -and $null -ne (Get-Entry $newPaths[$path] $method)) {
                $changes.Add([pscustomobject]@{ Breaking = $false; Kind = 'added operation'; Where = "$($method.ToUpperInvariant()) $path"; Detail = 'the operation was added' })
            }
        }
    }

    return $changes.ToArray()
}

<#
    Compares a generated client as committed with the same client generated again, file by file, and returns the
    relative paths that differ, are missing or are new. Line endings are ignored: the generator writes the platform's,
    and git stores LF. Only source files count; the generator's lock file names where it was run.
#>
function Compare-GeneratedClient {
    param(
        [Parameter(Mandatory)][string]$Committed,
        [Parameter(Mandatory)][string]$Regenerated,
        [string[]]$Include = @('*.cs')
    )

    function Read-Tree([string]$Root) {
        $files = @{}
        if (-not (Test-Path -LiteralPath $Root)) { return $files }
        $full = (Resolve-Path -LiteralPath $Root).Path
        foreach ($file in Get-ChildItem -LiteralPath $full -Recurse -File -Include $Include) {
            $relative = [System.IO.Path]::GetRelativePath($full, $file.FullName).Replace([System.IO.Path]::DirectorySeparatorChar, '/')
            $files[$relative] = [System.IO.File]::ReadAllText($file.FullName).Replace("`r`n", "`n")
        }
        return $files
    }

    $before = Read-Tree $Committed
    $after = Read-Tree $Regenerated
    $paths = @($before.Keys) + @($after.Keys) | Sort-Object -Unique
    foreach ($path in $paths) {
        if (-not $after.ContainsKey($path)) { [pscustomobject]@{ Path = $path; Change = 'no longer generated' } }
        elseif (-not $before.ContainsKey($path)) { [pscustomobject]@{ Path = $path; Change = 'not committed' } }
        elseif ($before[$path] -cne $after[$path]) { [pscustomobject]@{ Path = $path; Change = 'differs' } }
    }
}

Export-ModuleMember -Function Compare-OpenApiDocument, Compare-GeneratedClient
