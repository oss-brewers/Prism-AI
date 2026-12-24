namespace Prism.Agents.Tools;

/// <summary>Chooses the built-in tools of a provider, one at a time (design 06, section 10; plan 03, WP-2.9): a tool not added here is not
/// described, not created and cannot be called. A tool added twice keeps its last settings.</summary>
public sealed class BuiltInToolsBuilder
{
    private readonly Dictionary<string, Func<BuiltInFunction>> _tools = new(StringComparer.Ordinal);

    /// <summary>The tools chosen so far, by name, in the order they were first added.</summary>
    public IReadOnlyList<string> Tools => [.. _tools.Keys];

    /// <summary>Adds <c>http_fetch</c>, which fetches a URL through the outbound guard, from the hosts given, with a size cap and a content-type
    /// filter; read-only.</summary>
    /// <param name="configure">Sets the hosts it may fetch from (none by default), its cap and its content types.</param>
    /// <returns>This builder.</returns>
    public BuiltInToolsBuilder AddHttpFetch(Action<HttpFetchOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new HttpFetchOptions();
        configure(options);
        if (options.MaxResponseBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(configure), options.MaxResponseBytes, "The most bytes http_fetch reads must be positive.");
        }

        if (options.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(configure), options.Timeout, "The timeout of http_fetch must be positive.");
        }

        _tools[BuiltInTools.HttpFetch] = () => new HttpFetchTool(options);
        return this;
    }

    /// <summary>Adds <c>file_read</c>, which reads a text file of the run or its session through the file store; read-only.</summary>
    /// <param name="maxBytes">The most bytes it returns of a file. Default: 64 KiB.</param>
    /// <returns>This builder.</returns>
    public BuiltInToolsBuilder AddFileRead(int maxBytes = 64 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _tools[BuiltInTools.FileRead] = () => new FileReadTool(maxBytes);
        return this;
    }

    /// <summary>Adds <c>file_write</c>, which writes a text file of the run through the file store; state-changing.</summary>
    /// <returns>This builder.</returns>
    public BuiltInToolsBuilder AddFileWrite()
    {
        _tools[BuiltInTools.FileWrite] = static () => new FileWriteTool();
        return this;
    }

    /// <summary>Adds <c>file_list</c>, which lists the files of the run and its session; read-only.</summary>
    /// <returns>This builder.</returns>
    public BuiltInToolsBuilder AddFileList()
    {
        _tools[BuiltInTools.FileList] = static () => new FileListTool();
        return this;
    }

    /// <summary>Adds the three file tools.</summary>
    /// <returns>This builder.</returns>
    public BuiltInToolsBuilder AddFileTools() => AddFileRead().AddFileWrite().AddFileList();

    /// <summary>The provider of the tools chosen.</summary>
    /// <returns>The provider.</returns>
    public BuiltInToolProvider Build() => new([.. _tools.Values.Select(create => create())]);
}
