using System.Diagnostics.CodeAnalysis;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>The settings of the parser host pool, read from <c>Prism:Rag:ParserHost</c> (design document 05, section 5.3).</summary>
[ExcludeFromCodeCoverage(Justification = "Settings without behaviour.")]
public sealed record ParserHostOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string Section = "Prism:Rag:ParserHost";

    /// <summary>The most child processes at a time: the parses and page analyses that can run at once.</summary>
    public int PoolSize { get; init; } = 2;

    /// <summary>The longest one operation may take before its process is killed.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The most memory a child may use, in mebibytes: its resident set is watched against it, and its managed heap is held
    /// to three quarters of it by the runtime's hard heap limit.
    /// </summary>
    public int MemoryLimitMegabytes { get; init; } = 2048;

    /// <summary>The operations a child runs before it is replaced by a fresh one.</summary>
    public int RecycleAfterDocuments { get; init; } = 50;

    /// <summary>The most pages a parser in the host reads of one document.</summary>
    public int MaximumPages { get; init; } = 5000;

    /// <summary>The most pixels of one page image, such as a rendered page.</summary>
    public long MaximumPixelsPerPage { get; init; } = 40_000_000;

    /// <summary>How long a child may take to start and announce itself.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a cancelled operation may take to stop before its process is killed.</summary>
    public TimeSpan CancellationGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the time and memory of a running operation are checked.</summary>
    public TimeSpan MonitorInterval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long an input that crashed a child is remembered, so that a second crash on it is final.</summary>
    public TimeSpan PoisonMemory { get; init; } = TimeSpan.FromHours(24);

    /// <summary>
    /// The parser host to start: the path of <c>PrismRag.ParserHost</c> or of its <c>.dll</c>. Null, the default, takes the
    /// one installed next to this host.
    /// </summary>
    public string? ExecutablePath { get; init; }

    /// <summary>
    /// The folder the private folders of the operations are made in. Null, the default, takes the temporary folder of the
    /// system.
    /// </summary>
    public string? TemporaryDirectory { get; init; }

    /// <summary>
    /// The plugins the child loads. Empty, the default, takes those that registered a parser that runs in the parser host
    /// or a layout analyser, with the plugins they require.
    /// </summary>
    public IList<string> Plugins { get; init; } = [];
}
