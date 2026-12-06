# Writes an OpenAPI 3.0 copy of the API description for generators that read 3.0 better than 3.1 (WP-9.4): the Python
# client's generator turns 3.1's nullable unions into types it cannot import. The copy says the same with 3.0's words:
#
#   type: [X, "null"]                 -> type: X, nullable: true
#   type: ["integer", "string"]       -> type: integer (a 64-bit number the API also accepts as a string), without the pattern
#   oneOf: [{ $ref: S }, { type: "null" }] -> allOf: [{ $ref: S }], nullable: true
#   type: array without items         -> items: { type: string } (the API's lists of identifiers)
#   no security requirement           -> security: [{ apiKey: [] }], so that the client sends its API key
#                                        (routes that need none, such as sign-in, ignore it)
#   openapi: 3.1.x                    -> openapi: 3.0.3
#
# Nothing else changes, so the generated client speaks the same wire format as the description.

Set-StrictMode -Version Latest

function ConvertTo-OpenApi30Schema {
    param([Parameter(Mandatory)][AllowNull()]$Node)

    if ($Node -is [System.Collections.IDictionary]) {
        if ($Node.Contains('type') -and $Node['type'] -is [System.Collections.IList]) {
            $types = @($Node['type'] | Where-Object { $_ -ne 'null' })
            if ($types.Count -lt @($Node['type']).Count) { $Node['nullable'] = $true }
            if ($types.Count -eq 1) {
                $Node['type'] = $types[0]
            }
            elseif ($types -contains 'string' -and ($types -contains 'integer' -or $types -contains 'number')) {
                # A number the API also reads from a string: the client sends numbers.
                $Node['type'] = if ($types -contains 'integer') { 'integer' } else { 'number' }
                $Node.Remove('pattern')
            }
            else {
                $Node.Remove('type')
            }
        }

        foreach ($union in 'oneOf', 'anyOf') {
            if ($Node.Contains($union) -and $Node[$union] -is [System.Collections.IList]) {
                $others = @($Node[$union] | Where-Object { -not ($_ -is [System.Collections.IDictionary] -and $_.Contains('type') -and $_['type'] -eq 'null' -and $_.Count -eq 1) })
                if ($others.Count -lt @($Node[$union]).Count) {
                    $Node['nullable'] = $true
                    $Node.Remove($union)
                    if ($others.Count -eq 1) {
                        $only = $others[0]
                        if ($only -is [System.Collections.IDictionary] -and $only.Contains('$ref')) {
                            $Node['allOf'] = @($only)
                        }
                        else {
                            foreach ($key in @($only.Keys)) { if (-not $Node.Contains($key)) { $Node[$key] = $only[$key] } }
                        }
                    }
                    elseif ($others.Count -gt 1) {
                        $Node[$union] = $others
                    }
                }
            }
        }

        # The children last, so that a union still sees its { type: "null" } member as it was written.
        foreach ($key in @($Node.Keys)) {
            $Node[$key] = ConvertTo-OpenApi30Schema $Node[$key]
        }

        if ($Node.Contains('type') -and $Node['type'] -eq 'array' -and -not $Node.Contains('items')) {
            $Node['items'] = [ordered]@{ type = 'string' }
        }

        if ($Node.Contains('type') -and $Node['type'] -eq 'null') {
            $Node.Remove('type')
            $Node['nullable'] = $true
        }

        return $Node
    }

    if ($Node -is [System.Collections.IList] -and $Node -isnot [string]) {
        $items = [System.Collections.Generic.List[object]]::new()
        foreach ($item in $Node) { $items.Add((ConvertTo-OpenApi30Schema $item)) }
        return , $items
    }

    return $Node
}

<#
    Reads an OpenAPI 3.1 description and writes its 3.0 copy.
#>
function Write-OpenApi30 {
    param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination)

    $document = [System.IO.File]::ReadAllText($Source) | ConvertFrom-Json -AsHashtable -Depth 1024
    $converted = ConvertTo-OpenApi30Schema $document
    $converted['openapi'] = '3.0.3'
    if (-not $converted.Contains('security') -and $converted['components']['securitySchemes'].Contains('apiKey')) {
        $converted['security'] = @([ordered]@{ apiKey = @() })
    }
    [System.IO.File]::WriteAllText($Destination, ($converted | ConvertTo-Json -Depth 100))
}

Export-ModuleMember -Function Write-OpenApi30, ConvertTo-OpenApi30Schema
