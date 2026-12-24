BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/OpenApi30.psm1') -Force

    function ConvertFrom-Text([string]$Json) { return $Json | ConvertFrom-Json -AsHashtable -Depth 64 }
}

Describe 'OpenApi30' {
    It 'turns a nullable type list into one type with nullable' {
        $schema = ConvertTo-OpenApi30Schema (ConvertFrom-Text '{ "type": ["null", "string"], "description": "A name." }')

        $schema['type'] | Should -Be 'string'
        $schema['nullable'] | Should -BeTrue
        $schema['description'] | Should -Be 'A name.'
    }

    It 'reads a number the API also takes as a string as a number, without its pattern' {
        $schema = ConvertTo-OpenApi30Schema (ConvertFrom-Text '{ "type": ["null", "integer", "string"], "pattern": "^-?(?:0|[1-9]\\d*)$", "format": "int64" }')

        $schema['type'] | Should -Be 'integer'
        $schema['nullable'] | Should -BeTrue
        $schema.Contains('pattern') | Should -BeFalse
        $schema['format'] | Should -Be 'int64'
    }

    It 'turns a union with null into allOf with nullable' {
        $schema = ConvertTo-OpenApi30Schema (ConvertFrom-Text '{ "oneOf": [ { "type": "null" }, { "$ref": "#/components/schemas/Dataset" } ] }')

        $schema.Contains('oneOf') | Should -BeFalse
        $schema['allOf'][0]['$ref'] | Should -Be '#/components/schemas/Dataset'
        $schema['nullable'] | Should -BeTrue
    }

    It 'gives an array without items an item schema of strings, in nested schemas too' {
        $schema = ConvertTo-OpenApi30Schema (ConvertFrom-Text '{ "type": "object", "properties": { "datasets": { "type": ["null", "array"] } } }')

        $schema['properties']['datasets']['type'] | Should -Be 'array'
        $schema['properties']['datasets']['items']['type'] | Should -Be 'string'
        $schema['properties']['datasets']['nullable'] | Should -BeTrue
    }

    It 'writes a 3.0 document that asks for the API key' {
        $source = Join-Path $TestDrive 'v1.json'
        $destination = Join-Path $TestDrive 'v1-30.json'
        Set-Content -LiteralPath $source -Value '{ "openapi": "3.1.1", "paths": {}, "components": { "schemas": {}, "securitySchemes": { "apiKey": { "type": "http", "scheme": "bearer" } } } }'

        Write-OpenApi30 -Source $source -Destination $destination
        $written = Get-Content -Raw -LiteralPath $destination | ConvertFrom-Json -AsHashtable

        $written['openapi'] | Should -Be '3.0.3'
        $written['security'][0].Contains('apiKey') | Should -BeTrue
    }
}
