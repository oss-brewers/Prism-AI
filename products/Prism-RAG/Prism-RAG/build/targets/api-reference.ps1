# The API and MCP reference (C7.5): docs/reference/api.md rendered from the recorded API description openapi/v1.json and
# from the MCP server's tools, read from their attributes in src/Server/PrismRag.Server/Mcp. The page is generated: edit
# the routes' summaries or the tools' descriptions, then run this target. With -Check it renders nothing and fails when
# the committed page differs from what it would write.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$root = $Context.SolutionRoot
$descriptionPath = Join-Path $root 'openapi/v1.json'
$toolFolder = Join-Path $root 'src/Server/PrismRag.Server/Mcp'
$pagePath = Join-Path $root 'docs/reference/api.md'

<# Text for a table cell: one line, with the pipe escaped. #>
function Format-Cell([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { return '' }
    return (($Text -replace '\s+', ' ').Trim() -replace '\|', '\|')
}

<# The MCP tools of a source file: name, title, whether read-only, description and parameters, in the file's order. #>
function Read-McpTools([string]$Path) {
    $source = [IO.File]::ReadAllText($Path)
    $pattern = '\[McpServerTool\((?<attributes>[^\]]*)\)\]\s*\[Description\("(?<description>(?:[^"\\]|\\.)*)"\)\]\s*public\s+static\s+[^(]+\((?<parameters>.*?)\)\s*\{'
    foreach ($match in [regex]::Matches($source, $pattern, [Text.RegularExpressions.RegexOptions]::Singleline)) {
        $attributes = $match.Groups['attributes'].Value
        $parameters = foreach ($parameter in [regex]::Matches($match.Groups['parameters'].Value, '\[Description\("(?<text>(?:[^"\\]|\\.)*)"\)\]\s*(?<type>[\w<>?\[\]., ]+?)\s+(?<name>\w+)\s*(?:=\s*(?<default>[^,\r\n]+))?\s*(?:,|$)')) {
            $type = $parameter.Groups['type'].Value.Trim()
            $default = $parameter.Groups['default'].Value.Trim()
            [pscustomobject]@{
                Name        = $parameter.Groups['name'].Value
                Type        = $type
                Required    = (-not $parameter.Groups['default'].Success) -and (-not $type.EndsWith('?'))
                Default     = if ($default -and $default -ne 'null') { $default } else { '' }
                Description = [regex]::Unescape($parameter.Groups['text'].Value)
            }
        }

        [pscustomobject]@{
            Name        = [regex]::Match($attributes, 'Name\s*=\s*"([^"]+)"').Groups[1].Value
            Title       = [regex]::Match($attributes, 'Title\s*=\s*"([^"]+)"').Groups[1].Value
            ReadOnly    = $attributes -match 'ReadOnly\s*=\s*true'
            Description = [regex]::Unescape($match.Groups['description'].Value)
            Parameters  = @($parameters)
        }
    }
}

<# An operation without a summary is described by its name: WhoAmI as "Who am I", ListApiKeys as "List API keys". #>
function Format-OperationName([string]$Name) {
    $words = [regex]::Replace($Name, '(?<=[a-z0-9])(?=[A-Z])', ' ').ToLowerInvariant() -replace '\bapi\b', 'API' -replace '\bi\b', 'I'
    return $words.Substring(0, 1).ToUpperInvariant() + $words.Substring(1) + '.'
}

<# The type of an MCP parameter as a reader of JSON sees it. #>
function Format-ParameterType([string]$Type) {
    $bare = $Type.TrimEnd('?')
    switch -regex ($bare) {
        '^IReadOnlyList<string>$' { return 'string[]' }
        '^IReadOnlyList<(\w+)>$' { return "$($Matches[1] -replace '^Mcp', '')[]" }
        '^(int|long)$' { return 'integer' }
        '^(double|float|decimal)$' { return 'number' }
        '^bool$' { return 'boolean' }
        '^string$' { return 'string' }
        default { return ($bare -replace '^Mcp', '') }
    }
}

Write-Step 'Rendering the API and MCP reference'
$description = Get-Content -Raw -LiteralPath $descriptionPath | ConvertFrom-Json -AsHashtable
$methods = 'get', 'post', 'put', 'patch', 'delete'

# Every operation, by its first tag, in the order of the description's paths.
$byTag = [ordered]@{}
$operationCount = 0
foreach ($path in $description['paths'].Keys) {
    foreach ($method in $methods) {
        $operation = $description['paths'][$path][$method]
        if ($null -eq $operation) { continue }
        $tag = if ($operation['tags']) { $operation['tags'][0] } else { 'Other' }
        if (-not $byTag.Contains($tag)) { $byTag[$tag] = [System.Collections.Generic.List[object]]::new() }
        $byTag[$tag].Add([pscustomobject]@{
                Method     = $method.ToUpperInvariant()
                Path       = $path
                Summary    = if ($operation['summary']) { $operation['summary'] } elseif ($operation['description']) { $operation['description'] } else { Format-OperationName $operation['operationId'] }
                Operation  = $operation['operationId']
                Deprecated = [bool]$operation['deprecated']
            })
        $operationCount++
    }
}

$tools = @(Get-ChildItem -LiteralPath $toolFolder -Filter '*.cs' | Sort-Object Name -Descending | ForEach-Object { Read-McpTools $_.FullName })
if ($tools.Count -eq 0) { throw "No MCP tool was found in $toolFolder; the attribute pattern of this target no longer matches the source." }

$page = [Text.StringBuilder]::new()
$line = { param([string]$Text = '') [void]$page.Append($Text).Append("`n") }

& $line '# API and MCP reference'
& $line
& $line "**Level:** Intermediate → Advanced · **Status:** Generated from the build's API description ($($description['info']['title']) $($description['info']['version']), $($description['paths'].Count) paths, $operationCount operations) and the MCP server's $($tools.Count) tools"
& $line
& $line '<!-- Generated by ./build.ps1 api-reference from openapi/v1.json and src/Server/PrismRag.Server/Mcp. Do not edit by hand: change a route''s summary or a tool''s description, then run the target. -->'
& $line
& $line '## In short'
& $line
& $line 'Every route of Prism-RAG, by area, and every tool of its MCP server, with their parameters. The full contract, with every request and response schema, is the OpenAPI description: `openapi/v1.json` in the source, served by a running host at `/openapi/v1.json`, with reference pages at `/scalar`. The conventions every route follows (errors, paging, idempotency, entity tags, streams, long work) are in [APIs, clients and the CLI](../guide/apis-sdks-and-cli.md); the tools are explained in [Tools and the MCP server](../guide/tools-and-mcp.md).'
& $line
& $line '## Authentication'
& $line
& $line '| Scheme | How it is sent | What it is |'
& $line '|---|---|---|'
foreach ($name in $description['components']['securitySchemes'].Keys) {
    $scheme = $description['components']['securitySchemes'][$name]
    & $line "| ``$name`` | ``Authorization: Bearer …`` | $(Format-Cell $scheme['description']) |"
}
& $line
& $line 'Each route also needs a permission, `rag.<resource>.<action>`, or a grant on the resource it names; see [Access and API keys](../guide/access-and-api-keys.md).'
& $line
& $line '## Routes'
& $line
& $line 'Every path is under `/rag/v1`. The reference API host also answers `/api/v1` as an alias, for callers of the releases before; a host that embeds Prism-RAG serves `/rag/v1` alone.'
& $line
& $line '| Area | Operations |'
& $line '|---|---|'
foreach ($tag in $byTag.Keys) {
    $anchor = ($tag.ToLowerInvariant() -replace '[^a-z0-9 -]', '' -replace ' ', '-')
    & $line "| [$tag](#$anchor) | $($byTag[$tag].Count) |"
}

foreach ($tag in $byTag.Keys) {
    & $line
    & $line "### $tag"
    & $line
    & $line '| Method | Path | Operation | Summary |'
    & $line '|---|---|---|---|'
    foreach ($operation in $byTag[$tag]) {
        $summary = Format-Cell $operation.Summary
        if ($operation.Deprecated) { $summary = "**Deprecated.** $summary" }
        & $line "| $($operation.Method) | ``$($operation.Path)`` | ``$($operation.Operation)`` | $summary |"
    }
}

& $line
& $line '## MCP tools'
& $line
& $line 'The MCP server answers at `/mcp` over Streamable HTTP, statelessly, when `Prism:Rag:Mcp:Enabled` is true (the default). It needs the same credentials as the routes and the key scope `datasets:read`; each tool runs as its caller, under the caller''s tenant and access. A search tool the search store cannot serve is left out of the list the server gives.'
& $line
& $line '| Tool | Title | Read-only | Does |'
& $line '|---|---|---|---|'
foreach ($tool in $tools) {
    & $line "| [``$($tool.Name)``](#$($tool.Name -replace '_', '_')) | $(Format-Cell $tool.Title) | $(if ($tool.ReadOnly) { 'Yes' } else { 'No' }) | $(Format-Cell $tool.Description) |"
}

foreach ($tool in $tools) {
    & $line
    & $line "### $($tool.Name)"
    & $line
    & $line (Format-Cell $tool.Description)
    if ($tool.Parameters.Count -gt 0) {
        & $line
        & $line '| Parameter | Type | Required | Default | Description |'
        & $line '|---|---|---|---|---|'
        foreach ($parameter in $tool.Parameters) {
            $default = if ($parameter.Default) { "``$(Format-Cell ($parameter.Default -replace '"', ''))``" } else { '' }
            & $line "| ``$($parameter.Name)`` | $(Format-ParameterType $parameter.Type) | $(if ($parameter.Required) { 'Yes' } else { 'No' }) | $default | $(Format-Cell $parameter.Description) |"
        }
    }
}

& $line
& $line '## Related'
& $line
& $line '- [APIs, clients and the CLI](../guide/apis-sdks-and-cli.md) · [Tools and the MCP server](../guide/tools-and-mcp.md) · [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md) · [Configuration options](options.md)'

$text = $page.ToString()
$current = if (Test-Path -LiteralPath $pagePath) { [IO.File]::ReadAllText($pagePath).Replace("`r`n", "`n") } else { '' }
if ($Context.Check) {
    if ($current -ne $text) {
        throw 'docs/reference/api.md differs from the API description and the MCP tools: run ./build.ps1 api-reference.'
    }

    Write-Host 'docs/reference/api.md is current.'
    return
}

[IO.File]::WriteAllText($pagePath, $text, [Text.UTF8Encoding]::new($false))
Write-Host "Wrote docs/reference/api.md: $operationCount operations under $($byTag.Count) areas, $($tools.Count) MCP tools."
