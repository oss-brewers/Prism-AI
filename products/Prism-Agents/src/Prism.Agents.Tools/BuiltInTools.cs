namespace Prism.Agents.Tools;

/// <summary>The built-in tools of <c>PrismAI.Agents.Tools</c> (design 06, section 10; TOOL-10, a Could): their names, and a provider of those a
/// caller chooses. None is on by default: a host adds the ones it wants, one at a time, with <c>AddBuiltInTools</c>, and an agent takes them
/// by name like any provider's tools; or a definition built in code takes a provider of its own, with its own settings. Every call of them runs
/// through the tool pipeline, as a host function's does. <c>ask_user</c> and <c>execute_code</c> need the runtime, and are in the core
/// (<c>RuntimeTools</c>).</summary>
public static class BuiltInTools
{
    /// <summary>The name of the provider of the built-in tools.</summary>
    public const string ProviderName = "builtin";

    /// <summary>The name of the tool that fetches a URL through the outbound guard.</summary>
    public const string HttpFetch = "http_fetch";

    /// <summary>The name of the tool that reads a file of the run.</summary>
    public const string FileRead = "file_read";

    /// <summary>The name of the tool that writes a file of the run.</summary>
    public const string FileWrite = "file_write";

    /// <summary>The name of the tool that lists the files of the run.</summary>
    public const string FileList = "file_list";

    /// <summary>A provider of the built-in tools chosen, for a definition built in code: <c>AddTools(BuiltInTools.Create(t =&gt; t.AddHttpFetch(...)))</c>.</summary>
    /// <param name="configure">Chooses the tools, one at a time.</param>
    /// <returns>The provider; it describes only the tools chosen.</returns>
    public static BuiltInToolProvider Create(Action<BuiltInToolsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new BuiltInToolsBuilder();
        configure(builder);
        return builder.Build();
    }
}
