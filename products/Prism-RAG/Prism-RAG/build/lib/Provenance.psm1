# The provenance scan (build/targets/provenance.ps1): text that Prism-RAG has in common with the reference implementation,
# whose behaviour the requirements were derived from and whose code is never copied. Kept apart from the target so that it
# can be tested. Two kinds of match are found: a line that is the same once its spaces are evened out, and a passage of
# words that is the same whatever its line breaks, indentation, punctuation and case.

Set-StrictMode -Version Latest

# The organisations whose clones are not the reference implementation: the framework's and the owner's.
$script:OtherOwners = @('microsoft', 'oss-brewers')

if (-not ('PrismRagBuild.ProvenanceIndex' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Text;

namespace PrismRagBuild
{
    public sealed class ProvenanceMatch
    {
        public string Kind { get; set; } = "";
        public int Line { get; set; }
        public int EndLine { get; set; }
        public int Words { get; set; }
        public string Text { get; set; } = "";
        public string Source { get; set; } = "";
    }

    // The lines and the runs of words of the reference's files, and what a file has in common with them.
    public sealed class ProvenanceIndex
    {
        private readonly int _window;
        private readonly int _minimumLineLength;
        private readonly List<string> _files = new List<string>();
        private readonly Dictionary<string, long> _lines = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, long> _runs = new Dictionary<ulong, long>();

        public ProvenanceIndex(int window, int minimumLineLength)
        {
            if (window < 2) throw new ArgumentOutOfRangeException(nameof(window));
            _window = window;
            _minimumLineLength = minimumLineLength;
        }

        public int Files => _files.Count;
        public int Lines => _lines.Count;
        public int Runs => _runs.Count;

        // A line with every run of white space made one space, and none at either end.
        public static string Normalise(string line)
        {
            var text = new StringBuilder(line.Length);
            var space = false;
            foreach (var c in line)
            {
                if (char.IsWhiteSpace(c)) { space = text.Length > 0; continue; }
                if (space) { text.Append(' '); space = false; }
                text.Append(c);
            }
            return text.ToString();
        }

        private readonly struct Word
        {
            public Word(ulong hash, int line, int start, int end) { Hash = hash; Line = line; Start = start; End = end; }
            public ulong Hash { get; }
            public int Line { get; }
            public int Start { get; }
            public int End { get; }
        }

        // The words of a text (letters, digits and underscores), each with a hash of its lower-case form and its line.
        private static List<Word> Words(string text)
        {
            var words = new List<Word>();
            var line = 1;
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '\n') { line++; i++; continue; }
                if (!(char.IsLetterOrDigit(c) || c == '_')) { i++; continue; }
                var start = i;
                var hash = 14695981039346656037UL;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    hash = (hash ^ char.ToLowerInvariant(text[i])) * 1099511628211UL;
                    i++;
                }
                words.Add(new Word(hash, line, start, i));
            }
            return words;
        }

        private ulong RunHash(List<Word> words, int at)
        {
            var hash = 14695981039346656037UL;
            for (var k = 0; k < _window; k++) hash = (hash ^ words[at + k].Hash) * 1099511628211UL;
            return hash;
        }

        private static long Pack(int file, int line) => ((long)file << 32) | (uint)line;

        private string Source(long packed) => _files[(int)(packed >> 32)] + ":" + (int)(packed & 0xFFFFFFFF);

        public void Add(string path, string text)
        {
            var file = _files.Count;
            _files.Add(path);
            var number = 0;
            foreach (var line in text.Split('\n'))
            {
                number++;
                var normalised = Normalise(line);
                if (normalised.Length >= _minimumLineLength && !_lines.ContainsKey(normalised)) _lines[normalised] = Pack(file, number);
            }
            var words = Words(text);
            for (var at = 0; at + _window <= words.Count; at++)
            {
                var hash = RunHash(words, at);
                if (!_runs.ContainsKey(hash)) _runs[hash] = Pack(file, words[at].Line);
            }
        }

        // The lines of a text that the reference has, and its passages of at least minimumWords words that it has.
        public List<ProvenanceMatch> Scan(string text, int minimumWords)
        {
            var matches = new List<ProvenanceMatch>();
            var number = 0;
            foreach (var line in text.Split('\n'))
            {
                number++;
                var normalised = Normalise(line);
                if (normalised.Length >= _minimumLineLength && _lines.TryGetValue(normalised, out var at))
                {
                    matches.Add(new ProvenanceMatch { Kind = "line", Line = number, EndLine = number, Words = 0, Text = normalised, Source = Source(at) });
                }
            }

            var words = Words(text);
            var first = -1;
            long source = 0;
            for (var at = 0; at + _window <= words.Count + 1; at++)
            {
                var found = false;
                if (at + _window <= words.Count)
                {
                    found = _runs.TryGetValue(RunHash(words, at), out var where);
                    if (found && first < 0) { first = at; source = where; }
                }
                if (!found && first >= 0)
                {
                    var last = at - 1 + _window - 1;
                    var count = last - first + 1;
                    if (count >= minimumWords)
                    {
                        var passage = Normalise(text.Substring(words[first].Start, words[last].End - words[first].Start));
                        if (passage.Length > 300) passage = passage.Substring(0, 300) + " ...";
                        matches.Add(new ProvenanceMatch { Kind = "passage", Line = words[first].Line, EndLine = words[last].Line, Words = count, Text = passage, Source = Source(source) });
                    }
                    first = -1;
                }
            }
            return matches;
        }
    }
}
'@
}

<# The owner of a repository from its remote URL (https or ssh), in lower case, or nothing. #>
function Get-RepositoryOwner {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Url)

    if ($Url -match '^(?:[a-z]+://)?(?:[^@/]+@)?[^/:]+[:/]([^/]+)/[^/]+?(?:\.git)?/?$') { return $Matches[1].ToLowerInvariant() }
    return $null
}

<#
    The clone of the reference implementation under the first of the folders that holds one: the clone whose remote belongs
    neither to Microsoft nor to the owner's organisation. A folder that does not exist is passed over. Nothing when no folder
    holds one; an error when one folder holds several, which would make the scan guess.
#>
function Find-ReferenceClone {
    param([Parameter(Mandatory)][string[]]$Root)

    foreach ($candidate in $Root) {
        if (-not [System.IO.Directory]::Exists($candidate)) { continue }
        $found = @(foreach ($folder in [System.IO.Directory]::GetDirectories($candidate)) {
                $url = & git -C $folder remote get-url origin 2>$null
                if ($LASTEXITCODE -ne 0 -or -not $url) { continue }
                $owner = Get-RepositoryOwner "$url"
                if ($owner -and $owner -notin $script:OtherOwners) { $folder }
            })
        if ($found.Count -gt 1) { throw "More than one clone under $candidate could be the reference implementation: $($found -join ', '). Set PRISM_RAG_REFERENCE_PATH to the one to compare with." }
        if ($found.Count -eq 1) { return $found[0] }
    }
    return $null
}

<# Whether a path (relative, with forward slashes) is one the scan leaves out, and why. #>
function Get-ProvenanceExclusion {
    param([Parameter(Mandatory)][string]$Path, [AllowEmptyCollection()][object[]]$Excluded = @())

    foreach ($rule in $Excluded) {
        if ($Path -like $rule.pattern) { return $rule.reason }
    }
    return $null
}

function New-ProvenanceIndex {
    param([int]$Window = 12, [int]$MinimumLineLength = 50)

    return [PrismRagBuild.ProvenanceIndex]::new($Window, $MinimumLineLength)
}

<#
    What a file has in common with the reference, each match marked with the reason it was accepted, if it was: a line is
    accepted by its text, wherever it is, or by a pattern of generic lines (an import of a public package's names); a
    passage, by the file it is in.
#>
function Get-ProvenanceMatch {
    param(
        [Parameter(Mandatory)][PrismRagBuild.ProvenanceIndex]$Index,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Text,
        [int]$MinimumWords = 40,
        [AllowEmptyCollection()][object[]]$AcceptedLines = @(),
        [AllowEmptyCollection()][object[]]$GenericLines = @(),
        [AllowEmptyCollection()][object[]]$AcceptedPassages = @())

    $lines = @{}
    foreach ($accepted in $AcceptedLines) { $lines[[PrismRagBuild.ProvenanceIndex]::Normalise($accepted.text)] = $accepted.reason }
    foreach ($match in $Index.Scan($Text, $MinimumWords)) {
        $reason = if ($match.Kind -eq 'line') {
            if ($lines.ContainsKey($match.Text)) { $lines[$match.Text] }
            else { $GenericLines | Where-Object { $match.Text -cmatch $_.pattern } | ForEach-Object { $_.reason } | Select-Object -First 1 }
        }
        else { $AcceptedPassages | Where-Object { $Path -like $_.path } | ForEach-Object { $_.reason } | Select-Object -First 1 }
        [pscustomobject]@{
            Path     = $Path
            Kind     = $match.Kind
            Line     = $match.Line
            EndLine  = $match.EndLine
            Words    = $match.Words
            Text     = $match.Text
            Source   = $match.Source
            Accepted = $reason
        }
    }
}

Export-ModuleMember -Function Get-RepositoryOwner, Find-ReferenceClone, Get-ProvenanceExclusion, New-ProvenanceIndex, Get-ProvenanceMatch
