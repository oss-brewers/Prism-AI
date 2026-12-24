using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Security;
using Prism.Agents.Tools;

namespace Prism.Agents.Tools.Tests;

// WP-2.9: TCK-TOOL on the built-in tools (plan 03, WP-2.9; design 06, section 1), as a tool package's test project derives the suite: every tool
// of the package, offline, with the core's in-memory file store and a scripted web behind the guarded factory.

/// <summary>The built-in tools, with the services a host gives them. <c>file_read</c> has no valid call here: the kit makes each call in a run
/// of its own, which has no file, so a read of a file is a wrong call; <see cref="BuiltInToolsTests"/> reads files of a run.</summary>
public sealed class BuiltInToolFixture : ToolProviderFixture, IDisposable
{
    private readonly ScriptedWeb _web = new ScriptedWeb().Page("https://docs.example.com/guide", "<h1>Guide</h1>").Page("https://docs.example.com/data", """{"a":1}""", "application/json");
    private readonly ServiceProvider _services;

    public BuiltInToolFixture()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        services.AddSingleton<IGuardedHttpClientFactory>(_web);
        _services = services.BuildServiceProvider();
    }

    public override IToolProvider Provider { get; } = BuiltInTools.Create(t => t.AddHttpFetch(o => o.AllowedHosts.Add("docs.example.com")).AddFileTools());

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new(BuiltInTools.HttpFetch, new Dictionary<string, object?> { ["url"] = "https://docs.example.com/guide" }),
        new(BuiltInTools.HttpFetch, new Dictionary<string, object?> { ["url"] = "https://docs.example.com/data" }),
        new(BuiltInTools.FileWrite, new Dictionary<string, object?> { ["name"] = "notes.md", ["content"] = "# Notes", ["media_type"] = "text/markdown" }),
        new(BuiltInTools.FileList, new Dictionary<string, object?>()),
    ];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } =
    [
        new(BuiltInTools.HttpFetch, new Dictionary<string, object?>()),
        new(BuiltInTools.HttpFetch, new Dictionary<string, object?> { ["url"] = "https://elsewhere.example.net/" }),
        new(BuiltInTools.HttpFetch, new Dictionary<string, object?> { ["url"] = "file:///etc/passwd" }),
        new(BuiltInTools.FileRead, new Dictionary<string, object?> { ["file_id"] = "no-such-file" }),
        new(BuiltInTools.FileRead, new Dictionary<string, object?>()),
        new(BuiltInTools.FileWrite, new Dictionary<string, object?> { ["name"] = "x.txt" }),
    ];

    public override IServiceProvider Services => _services;

    public override bool CallsOut => true;

    public override IReadOnlyList<ToolKitRequest> Requests => [.. _web.Requests];

    public void Dispose() => _services.Dispose();
}

[Trait("Category", "Conformance")]
public sealed class BuiltInToolConformance(BuiltInToolFixture fixture) : ToolProviderConformanceTests<BuiltInToolFixture>(fixture), IClassFixture<BuiltInToolFixture>;
