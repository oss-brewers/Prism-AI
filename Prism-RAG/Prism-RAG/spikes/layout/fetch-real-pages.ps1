#requires -Version 7
<#
.SYNOPSIS
    Fetches pages of real documents whose regions were labelled by people: sixty pages of the test split of
    the DocLayNet data set, spread evenly over it. Each row of that data set carries the page as a PDF and
    the labelled boxes. The pages are written to .work/real with a truth file in the form the harness reads.

    The pages are not committed. The data set is described by its authors as available under the
    CDLA-Permissive-1.0 licence; the hub lists its licence as "other". Check before redistributing a page.
#>
[CmdletBinding()]
param(
    [int] $Count = 60,
    [string] $Dataset = 'docling-project/DocLayNet-v1.2',
    [string] $Revision = '0daf93102e2efce76c3e11a274a5e0d0969391d3'
)

$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '.work/real'
New-Item -ItemType Directory -Force $out | Out-Null

# The categories of the data set, by their identifiers, and the class of the design each one becomes.
$classes = @{ 1 = 'caption'; 2 = 'text'; 3 = 'formula'; 4 = 'list'; 5 = 'footer'; 6 = 'header'; 7 = 'figure'; 8 = 'title'; 9 = 'table'; 10 = 'text'; 11 = 'title' }
$api = 'https://datasets-server.huggingface.co'
$encoded = [uri]::EscapeDataString($Dataset)
$total = (Invoke-RestMethod "$api/rows?dataset=$encoded&config=default&split=test&offset=0&length=1&revision=$Revision" -TimeoutSec 120).num_rows_total
$step = [Math]::Floor($total / $Count)
$pages = [System.Collections.Generic.List[object]]::new()

for ($i = 0; $i -lt $Count; $i++) {
    $offset = $i * $step
    $row = $null
    for ($attempt = 1; $attempt -le 4 -and -not $row; $attempt++) {
        try { $row = (Invoke-RestMethod "$api/rows?dataset=$encoded&config=default&split=test&offset=$offset&length=1&revision=$Revision" -TimeoutSec 120).rows[0].row }
        catch { Start-Sleep -Seconds (5 * $attempt) }
    }
    if (-not $row) {
        # A row the service cannot serve: its neighbour takes its place.
        $offset++
        try { $row = (Invoke-RestMethod "$api/rows?dataset=$encoded&config=default&split=test&offset=$offset&length=1&revision=$Revision" -TimeoutSec 120).rows[0].row }
        catch { Write-Host "row $offset could not be fetched"; continue }
    }

    $meta = $row.metadata
    $id = 'r{0:00}-{1}' -f ($i + 1), $meta.doc_category
    [IO.File]::WriteAllBytes((Join-Path $out "$id.pdf"), [Convert]::FromBase64String($row.pdf))
    $scaleX = $meta.original_width / $meta.coco_width
    $scaleY = $meta.original_height / $meta.coco_height
    $regions = for ($k = 0; $k -lt $row.bboxes.Count; $k++) {
        $box = $row.bboxes[$k]
        [ordered]@{
            class = $classes[[int] $row.category_id[$k]]
            box   = [ordered]@{ x0 = $box[0] * $scaleX; y0 = $box[1] * $scaleY; x1 = ($box[0] + $box[2]) * $scaleX; y1 = ($box[1] + $box[3]) * $scaleY }
            order = -1
            lines = @()
        }
    }
    $pages.Add([ordered]@{
            id = $id; file = "$id.pdf"; category = $meta.doc_category; language = 'en'; scanned = $false
            width = $meta.original_width; height = $meta.original_height; regions = @($regions)
            source = "$Dataset test row $offset, $($meta.original_filename) page $($meta.page_no)"
        })
    Write-Host ("{0}  {1} regions  {2}" -f $id, $row.bboxes.Count, $meta.original_filename)
}

[IO.File]::WriteAllText((Join-Path $out 'truth.json'), (ConvertTo-Json @($pages) -Depth 8))
Write-Host "$($pages.Count) pages written to $out"
