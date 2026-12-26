# The provenance scan: what Prism-RAG's tracked files have in common with the reference implementation, from which the
# functional scope was derived by analysing its behaviour. Its code is never copied (the repository's rules); this shows
# it. Every line of 50 characters or more that is the same once spaces are evened out, and every passage of 40 words or
# more that is the same whatever its line breaks, indentation, punctuation and case, is a finding, unless
# build/provenance.json leaves its file out or accepts it with a reason. Any other finding fails the target.
#
# The clone is the one whose remote belongs neither to Microsoft nor to the owner's organisation, under references/ in the
# repository or, failing that, under ../references beside it; or the folder PRISM_RAG_REFERENCE_PATH names. Without one there is nothing to compare with, and the target says so and
# passes. The report, under artifacts/provenance, names the reference only as "the reference implementation" and its
# commit, so that it can be handed on as it is.
param([Parameter(Mandatory)][hashtable]$Context)
. (Join-Path $PSScriptRoot '_common.ps1')
Import-Module (Join-Path $PSScriptRoot '../lib/Provenance.psm1') -Force

$repositoryRoot = (& git -C $Context.SolutionRoot rev-parse --show-toplevel).Trim()
$searched = @((Join-Path $repositoryRoot 'references'), (Join-Path (Split-Path -Parent $repositoryRoot) 'references'))
$reference = if ($env:PRISM_RAG_REFERENCE_PATH) { $env:PRISM_RAG_REFERENCE_PATH } else { Find-ReferenceClone -Root $searched }
if (-not $reference -or -not [System.IO.Directory]::Exists($reference)) {
    Write-Host 'No clone of the reference implementation was found under references/ in the repository or ../references beside it (or at PRISM_RAG_REFERENCE_PATH), so there is nothing to compare with.'
    exit 0
}

$settings = [System.IO.File]::ReadAllText((Join-Path $Context.SolutionRoot 'build/provenance.json')) | ConvertFrom-Json
$referenceCommit = (& git -C $reference rev-parse HEAD).Trim()
$textFiles = '^\.(cs|csproj|props|targets|ps1|psm1|ts|tsx|js|jsx|mjs|cjs|py|go|md|txt|json|yaml|yml|toml|html|css|less|scss|sql|sh|liquid|prompt|xml|csv|tsv|ini|cfg|conf|j2|jinja|tmpl)$'

# The reference's text files, without its history, its installed packages and its lock files. A file over 2 MB is data.
Write-Step "Reading the reference implementation at $($referenceCommit.Substring(0, 12))"
$index = New-ProvenanceIndex -Window 12 -MinimumLineLength 50
$pending = [System.Collections.Generic.Stack[string]]::new()
$pending.Push($reference)
while ($pending.Count -gt 0) {
    $folder = $pending.Pop()
    foreach ($child in [System.IO.Directory]::GetDirectories($folder)) {
        if ([System.IO.Path]::GetFileName($child) -notin '.git', 'node_modules') { $pending.Push($child) }
    }
    foreach ($file in [System.IO.Directory]::GetFiles($folder)) {
        $name = [System.IO.Path]::GetFileName($file)
        if ([System.IO.Path]::GetExtension($name) -notmatch $textFiles -or $name -match 'lock') { continue }
        if ((New-Object System.IO.FileInfo $file).Length -gt 2MB) { continue }
        $index.Add([System.IO.Path]::GetRelativePath($reference, $file).Replace('\', '/'), [System.IO.File]::ReadAllText($file))
    }
}
Write-Host "  $($index.Files) files, $($index.Lines) distinct lines of 50 characters or more, $($index.Runs) runs of 12 words."

# Prism-RAG's tracked files: the code, the specifications and the root documents.
Write-Step 'Comparing the tracked files of Prism-RAG'
$tracked = @(& git -C $repositoryRoot ls-files -- Prism-RAG design product implementation '*.md' | Where-Object { $_ -notmatch '/' -or $_ -match '^(Prism-RAG|design|product|implementation)/' } | Sort-Object -Unique)
$found = [System.Collections.Generic.List[object]]::new()
$scanned = 0
$left = [System.Collections.Generic.List[object]]::new()
foreach ($path in $tracked) {
    if ([System.IO.Path]::GetExtension($path) -notmatch $textFiles) { continue }
    $reason = Get-ProvenanceExclusion -Path $path -Excluded @($settings.excludedPaths)
    if ($reason) { $left.Add([pscustomobject]@{ Path = $path; Reason = $reason }); continue }
    $full = Join-Path $repositoryRoot $path
    if (-not [System.IO.File]::Exists($full)) { continue }
    $scanned++
    foreach ($match in (Get-ProvenanceMatch -Index $index -Path $path -Text ([System.IO.File]::ReadAllText($full)) -MinimumWords 40 `
                -AcceptedLines @($settings.acceptedLines) -GenericLines @($settings.genericLines) -AcceptedPassages @($settings.acceptedPassages))) { $found.Add($match) }
}
$findings = @($found | Where-Object { -not $_.Accepted })
$accepted = @($found | Where-Object Accepted)

# The report, in Markdown for people and JSON for tools.
$output = Join-Path $Context.ArtifactsRoot 'provenance'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$ourCommit = (& git -C $repositoryRoot rev-parse HEAD).Trim()
$dirty = if (& git -C $repositoryRoot status --porcelain -- Prism-RAG design product implementation) { ' (with uncommitted changes)' } else { '' }
$report = [System.Collections.Generic.List[string]]::new()
$report.Add('# Provenance scan')
$report.Add('')
$report.Add("Prism-RAG at ``$ourCommit``$dirty, compared with the reference implementation at ``$referenceCommit``, on $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm')) UTC.")
$report.Add('')
$report.Add("The reference's text files without its history, installed packages and lock files: $($index.Files) files. Prism-RAG's tracked text files compared: $scanned; left out by rule: $($left.Count).")
$report.Add('A finding is a line of 50 characters or more that is the same once spaces are evened out, or a passage of 40 words or more that is the same whatever its line breaks, indentation, punctuation and case.')
$report.Add('')
$report.Add("## Findings: $($findings.Count)")
$report.Add('')
if ($findings.Count -eq 0) { $report.Add('None.') }
else {
    $report.Add('| File | Lines | Kind | Text | Reference |')
    $report.Add('|---|---|---|---|---|')
    foreach ($f in $findings) { $report.Add("| $($f.Path) | $($f.Line)–$($f.EndLine) | $($f.Kind)$(if ($f.Words) { ", $($f.Words) words" }) | ``$($f.Text.Replace('|', '\|').Replace('`', "'"))`` | $($f.Source) |") }
}
$report.Add('')
$report.Add("## Accepted matches: $($accepted.Count)")
$report.Add('')
if ($accepted.Count -gt 0) {
    $report.Add('| File | Lines | Kind | Text | Why it is accepted |')
    $report.Add('|---|---|---|---|---|')
    foreach ($a in $accepted) { $report.Add("| $($a.Path) | $($a.Line)–$($a.EndLine) | $($a.Kind) | ``$($a.Text.Replace('|', '\|').Replace('`', "'"))`` | $($a.Accepted) |") }
}
$report.Add('')
$report.Add('## Files left out')
$report.Add('')
foreach ($group in ($left | Group-Object Reason)) { $report.Add("- $($group.Count) file(s): $($group.Name)") }
[System.IO.File]::WriteAllLines((Join-Path $output 'report.md'), $report)
[System.IO.File]::WriteAllText((Join-Path $output 'report.json'), ([ordered]@{
            prismRagCommit = $ourCommit; uncommittedChanges = [bool]$dirty; referenceCommit = $referenceCommit
            referenceFiles = $index.Files; filesCompared = $scanned; filesLeftOut = $left.Count
            findings = $findings; accepted = $accepted
        } | ConvertTo-Json -Depth 5))

Write-Host "  $scanned files compared, $($left.Count) left out by rule; $($accepted.Count) accepted match(es), $($findings.Count) finding(s)."
foreach ($f in $findings) { Write-Host "  $($f.Path):$($f.Line) $($f.Kind) like $($f.Source): $($f.Text.Substring(0, [Math]::Min(100, $f.Text.Length)))" }
Write-Host "Report: $(Join-Path $output 'report.md')"
if ($findings.Count -gt 0) {
    Write-Host 'Rewrite what was copied. A match that is generic (a framework template, a standard idiom) goes in build/provenance.json with its reason.'
    exit 1
}
exit 0
