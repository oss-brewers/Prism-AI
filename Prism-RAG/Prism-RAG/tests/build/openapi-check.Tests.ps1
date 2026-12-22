BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '../../build/lib/OpenApiDiff.psm1') -Force

    $script:BaselineJson = @'
{
  "openapi": "3.1.0",
  "paths": {
    "/api/v1/datasets": {
      "get": { "responses": { "200": { "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/Dataset" } } } } } } },
      "post": {
        "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/CreateDataset" } } } },
        "responses": { "201": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Dataset" } } } } }
      }
    },
    "/api/v1/datasets/{id}": {
      "delete": { "responses": { "204": { "description": "Deleted" } } }
    }
  },
  "components": { "schemas": {
    "Dataset": { "type": "object", "required": ["id", "name"], "properties": {
      "id": { "type": "string" }, "name": { "type": "string" }, "chunkCount": { "type": "integer" },
      "sharingScope": { "type": "string", "enum": ["private", "workspace"] } } },
    "CreateDataset": { "type": "object", "required": ["name"], "properties": {
      "name": { "type": "string" }, "description": { "type": "string" } } }
  } }
}
'@

    function Get-Document([scriptblock]$Change = $null) {
        $document = $script:BaselineJson | ConvertFrom-Json -AsHashtable
        if ($Change) { & $Change $document }
        return $document
    }

    function Compare-WithBaseline([scriptblock]$Change) {
        return @(Compare-OpenApiDocument -Baseline (Get-Document) -Current (Get-Document $Change))
    }
}

Describe 'Compare-OpenApiDocument' {
    It 'identical documents pass' {
        @(Compare-OpenApiDocument -Baseline (Get-Document) -Current (Get-Document)).Count | Should -Be 0
    }

    It 'additive change passes with a notice' {
        $changes = Compare-WithBaseline {
            param($d)
            $d.paths['/api/v1/documents'] = @{ get = @{ responses = @{ '200' = @{ description = 'ok' } } } }
            $d.paths['/api/v1/datasets/{id}'].get = @{ responses = @{ '200' = @{ description = 'ok' } } }
            $d.components.schemas.Dataset.properties.createdAt = @{ type = 'string'; format = 'date-time' }
            $d.components.schemas.CreateDataset.properties.language = @{ type = 'string' }
        }

        @($changes | Where-Object Breaking).Count | Should -Be 0
        ($changes.Kind | Sort-Object -Unique) | Should -Be @('added operation', 'added path', 'added property')
    }

    It 'removed operation is breaking' {
        $changes = Compare-WithBaseline { param($d) $d.paths['/api/v1/datasets'].Remove('post') }

        $breaking = @($changes | Where-Object Breaking)
        $breaking.Count | Should -Be 1
        $breaking[0].Kind | Should -Be 'removed operation'
        $breaking[0].Where | Should -Be 'POST /api/v1/datasets'
    }

    It 'removed path is breaking' {
        $changes = Compare-WithBaseline { param($d) $d.paths.Remove('/api/v1/datasets/{id}') }

        @($changes | Where-Object Breaking).Kind | Should -Be @('removed path')
    }

    It 'new required request property is breaking' {
        $changes = Compare-WithBaseline {
            param($d)
            $d.components.schemas.CreateDataset.properties.embeddingModel = @{ type = 'string' }
            $d.components.schemas.CreateDataset.required = @('name', 'embeddingModel')
        }

        $breaking = @($changes | Where-Object Breaking)
        $breaking.Count | Should -Be 1
        $breaking[0].Kind | Should -Be 'new required property'
        $breaking[0].Where | Should -Match 'request\.embeddingModel$'
    }

    It 'an existing request property that becomes required is breaking' {
        $changes = Compare-WithBaseline { param($d) $d.components.schemas.CreateDataset.required = @('name', 'description') }

        @($changes | Where-Object Breaking).Kind | Should -Be @('new required property')
    }

    It 'removed response property is breaking' {
        $changes = Compare-WithBaseline { param($d) $d.components.schemas.Dataset.properties.Remove('chunkCount') }

        $breaking = @($changes | Where-Object Breaking)
        # The schema is used by two responses: the list and the created dataset.
        $breaking.Count | Should -Be 2
        ($breaking.Kind | Sort-Object -Unique) | Should -Be @('removed property')
        ($breaking.Where -join ' ') | Should -Match 'GET /api/v1/datasets response 200\[\]\.chunkCount'
    }

    It 'a removed request property is not breaking' {
        $changes = Compare-WithBaseline { param($d) $d.components.schemas.CreateDataset.properties.Remove('description') }

        @($changes | Where-Object Breaking).Count | Should -Be 0
        $changes.Kind | Should -Be @('removed property')
    }

    It 'enum value removed is breaking' {
        $changes = Compare-WithBaseline { param($d) $d.components.schemas.Dataset.properties.sharingScope.enum = @('private') }

        $breaking = @($changes | Where-Object Breaking)
        ($breaking.Kind | Sort-Object -Unique) | Should -Be @('narrowed enum')
        $breaking[0].Detail | Should -Match "'workspace'"
    }

    It 'an added enum value is additive' {
        $changes = Compare-WithBaseline { param($d) $d.components.schemas.Dataset.properties.sharingScope.enum = @('private', 'workspace', 'link') }

        @($changes | Where-Object Breaking).Count | Should -Be 0
        ($changes.Kind | Sort-Object -Unique) | Should -Be @('widened enum')
    }

    It 'changed type is breaking' {
        $changes = Compare-WithBaseline { param($d) $d.components.schemas.Dataset.properties.chunkCount = @{ type = 'string' } }

        $breaking = @($changes | Where-Object Breaking)
        ($breaking.Kind | Sort-Object -Unique) | Should -Be @('changed type')
        $breaking[0].Detail | Should -Be 'integer became string'
    }
}

Describe 'Compare-GeneratedClient' {
    BeforeEach {
        $script:Committed = Join-Path $TestDrive "committed-$([guid]::NewGuid())"
        $script:Regenerated = Join-Path $TestDrive "regenerated-$([guid]::NewGuid())"
        foreach ($root in $script:Committed, $script:Regenerated) {
            New-Item -ItemType Directory -Force -Path (Join-Path $root 'Models') | Out-Null
            Set-Content -LiteralPath (Join-Path $root 'Client.cs') -Value 'class Client {}' -NoNewline
            Set-Content -LiteralPath (Join-Path $root 'Models/User.cs') -Value "class User`n{`n}" -NoNewline
        }
    }

    It 'the same client passes, whatever the line endings' {
        Set-Content -LiteralPath (Join-Path $script:Regenerated 'Models/User.cs') -Value "class User`r`n{`r`n}" -NoNewline

        @(Compare-GeneratedClient -Committed $script:Committed -Regenerated $script:Regenerated) | Should -HaveCount 0
    }

    It 'a changed, a new and a removed file are each reported' {
        Set-Content -LiteralPath (Join-Path $script:Regenerated 'Client.cs') -Value 'class Client { int Seeded; }' -NoNewline
        Set-Content -LiteralPath (Join-Path $script:Regenerated 'Models/Dataset.cs') -Value 'class Dataset {}' -NoNewline
        Remove-Item -LiteralPath (Join-Path $script:Regenerated 'Models/User.cs')

        $drift = @(Compare-GeneratedClient -Committed $script:Committed -Regenerated $script:Regenerated)

        $drift | ForEach-Object { "$($_.Path): $($_.Change)" } | Should -Be @('Client.cs: differs', 'Models/Dataset.cs: not committed', 'Models/User.cs: no longer generated')
    }

    It 'the generator''s lock file does not count' {
        Set-Content -LiteralPath (Join-Path $script:Regenerated 'kiota-lock.json') -Value '{ "descriptionLocation": "elsewhere" }'

        @(Compare-GeneratedClient -Committed $script:Committed -Regenerated $script:Regenerated) | Should -HaveCount 0
    }
}
