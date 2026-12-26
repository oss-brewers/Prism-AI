# The documentation site (WP-9.12): every page of docs/ rendered to HTML in artifacts/docs-site, with the API description
# beside it, for the release pipeline to publish. The Markdown is rendered by PowerShell's own ConvertFrom-Markdown, so the
# site needs no tool of its own. A link to another page of docs/ points at its HTML page; a link out of docs/ (to the
# specifications or the source) points at the file on GitHub, at PRISM_RAG_DOCS_SOURCE_URL (by default the repository at
# the commit being built). A link that resolves to nothing fails the build, as release-check's does.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')

$docs = Join-Path $Context.SolutionRoot 'docs'
$repository = Split-Path -Parent $Context.SolutionRoot
$site = Join-Path $Context.ArtifactsRoot 'docs-site'
$commit = (& git -C $repository rev-parse HEAD 2>$null)
$source = if ($env:PRISM_RAG_DOCS_SOURCE_URL) { $env:PRISM_RAG_DOCS_SOURCE_URL.TrimEnd('/') } else { "https://github.com/oss-brewers/Prism-RAG/blob/$(if ($commit) { $commit } else { 'master' })" }
$version = if ($env:PRISM_RAG_VERSION) { $env:PRISM_RAG_VERSION } else {
    [regex]::Match((Get-Content -Raw -LiteralPath (Join-Path $Context.SolutionRoot 'Directory.Build.props')), '<VersionPrefix>([^<]+)</VersionPrefix>').Groups[1].Value
}

if (Test-Path -LiteralPath $site) { Remove-Item -LiteralPath $site -Recurse -Force }
New-Item -ItemType Directory -Force -Path $site | Out-Null

$style = @'
body { font-family: system-ui, sans-serif; max-width: 60rem; margin: 2rem auto; padding: 0 1rem; line-height: 1.5; color: #1f2328; }
header { border-bottom: 1px solid #d0d7de; margin-bottom: 1.5rem; padding-bottom: .5rem; }
table { border-collapse: collapse; display: block; overflow-x: auto; }
th, td { border: 1px solid #d0d7de; padding: .25rem .5rem; vertical-align: top; }
code, pre { background: #f6f8fa; border-radius: 4px; }
pre { padding: .75rem; overflow-x: auto; }
'@

Write-Step "Rendering the documentation of $version"
$pages = @(Get-ChildItem -LiteralPath $docs -Recurse -Filter '*.md')
$broken = [System.Collections.Generic.List[string]]::new()
foreach ($page in $pages) {
    $relative = [IO.Path]::GetRelativePath($docs, $page.FullName).Replace('\', '/')
    $markdown = [IO.File]::ReadAllText($page.FullName)

    # Each relative link: to a page of docs/, its HTML page; out of docs/, the file on GitHub; to nothing, a failure.
    $markdown = [regex]::Replace($markdown, '\]\((?!https?:|mailto:|#)([^)#\s]+)(#[^)\s]*)?\)', {
            param($match)
            $target = $match.Groups[1].Value
            $anchor = $match.Groups[2].Value
            $resolved = [IO.Path]::GetFullPath((Join-Path $page.DirectoryName $target))
            if (-not (Test-Path -LiteralPath $resolved)) {
                $broken.Add("${relative}: $target")
                return $match.Value
            }

            $inside = [IO.Path]::GetRelativePath($docs, $resolved).Replace('\', '/')
            if (-not $inside.StartsWith('..') -and $resolved.EndsWith('.md')) {
                return "]($($target -replace '\.md$', '.html')$anchor)"
            }

            if (-not $inside.StartsWith('..')) {
                return $match.Value
            }

            $fromRepository = [IO.Path]::GetRelativePath($repository, $resolved).Replace('\', '/')
            return "]($source/$fromRepository$anchor)"
        })

    $html = ($markdown | ConvertFrom-Markdown).Html
    $title = [regex]::Match($markdown, '(?m)^#\s+(.+)$').Groups[1].Value
    $depth = ($relative.Split('/').Count - 1)
    $start = if ($depth -eq 0) { 'README.html' } else { ('../' * $depth) + 'README.html' }
    $document = @"
<!DOCTYPE html>
<html lang="en-GB">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>$([System.Net.WebUtility]::HtmlEncode($title)) · Prism-RAG $version</title>
<style>$style</style>
</head>
<body>
<header><a href="$start">Prism-RAG $version documentation</a></header>
<main>
$html
</main>
</body>
</html>
"@
    $output = Join-Path $site ($relative -replace '\.md$', '.html')
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $output) | Out-Null
    [IO.File]::WriteAllText($output, $document.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false))
}

# Images and other files the pages show, as they are.
Get-ChildItem -LiteralPath $docs -Recurse -File | Where-Object { $_.Extension -ne '.md' } | ForEach-Object {
    $target = Join-Path $site ([IO.Path]::GetRelativePath($docs, $_.FullName))
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath $_.FullName -Destination $target
}

[IO.File]::WriteAllText((Join-Path $site 'index.html'), "<!DOCTYPE html><meta charset=`"utf-8`"><meta http-equiv=`"refresh`" content=`"0; url=README.html`"><title>Prism-RAG $version</title><a href=`"README.html`">Prism-RAG $version documentation</a>`n")
New-Item -ItemType Directory -Force -Path (Join-Path $site 'api') | Out-Null
Copy-Item -LiteralPath (Join-Path $Context.SolutionRoot 'openapi/v1.json') -Destination (Join-Path $site 'api/v1.json')

if ($broken.Count -gt 0) {
    Write-Host 'Links that resolve to nothing:'
    $broken | ForEach-Object { Write-Host "  $_" }
    throw "$($broken.Count) documentation link(s) are broken."
}

Write-Host "Rendered $($pages.Count) pages to $site."
