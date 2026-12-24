using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tools;
using static Prism.Agents.Tools.Tests.ToolCalls;

namespace Prism.Agents.Tools.Tests;

/// <summary>WP-2.9: the built-in tools (design 06, section 10; TOOL-10, HIL-4). Each declares a risk class and a schema; <c>http_fetch</c> reaches
/// only the hosts it was added with, only through the guarded factory, and never an address the guard refuses; the file tools see the files of
/// the run and its session only, of its tenant only, through the file store; and none is registered, described or given to an agent unless
/// asked for.</summary>
[Trait("Category", "Component")]
public sealed class BuiltInToolsTests
{
    private static BuiltInToolProvider All(Action<HttpFetchOptions>? fetch = null) =>
        BuiltInTools.Create(t => t.AddHttpFetch(fetch ?? (o => o.AllowedHosts.Add("docs.example.com"))).AddFileTools());

    [Fact]
    public void Each_tools_descriptor_has_a_risk_and_a_schema()
    {
        var described = All().Describe().ToDictionary(d => d.Name);

        described.Keys.Should().BeEquivalentTo([BuiltInTools.HttpFetch, BuiltInTools.FileRead, BuiltInTools.FileWrite, BuiltInTools.FileList]);
        described.Values.Concat([RuntimeTools.AskUserDescriptor, RuntimeTools.ExecuteCodeDescriptor]).Should().AllSatisfy(d =>
        {
            Enum.IsDefined(d.Risk).Should().BeTrue();
            d.ParameterSchema.GetProperty("type").GetString().Should().Be("object");
            d.Description.Should().NotBeNullOrWhiteSpace();
        });
        described.ToDictionary(p => p.Key, p => p.Value.Risk).Should().BeEquivalentTo(new Dictionary<string, ToolRisk>
        {
            [BuiltInTools.HttpFetch] = ToolRisk.ReadOnly,
            [BuiltInTools.FileRead] = ToolRisk.ReadOnly,
            [BuiltInTools.FileWrite] = ToolRisk.StateChanging,
            [BuiltInTools.FileList] = ToolRisk.ReadOnly,
        });
        (RuntimeTools.AskUserDescriptor.Risk, RuntimeTools.ExecuteCodeDescriptor.Risk, RuntimeTools.ExecuteCodeDescriptor.RequiresSandbox)
            .Should().Be((ToolRisk.ReadOnly, ToolRisk.StateChanging, true));
        RuntimeTools.AskUser().AdditionalProperties[ToolDescriptor.RiskProperty].Should().Be(ToolRisk.ReadOnly, "an agent adds it with AddTool(function) and its declared class");
    }

    [Fact]
    public async Task Each_created_function_declares_its_descriptors_name_schema_and_risk()
    {
        var provider = All(o => o.Timeout = TimeSpan.FromSeconds(7));
        var functions = await provider.CreateToolsAsync(new ToolActivationContext(Acme, RunId.New(TimeProvider.System), "assistant", null, new ServiceCollection().BuildServiceProvider()), Ct);

        foreach (var descriptor in provider.Describe())
        {
            var function = functions.Single(f => f.Name == descriptor.Name);
            JsonElement.DeepEquals(function.JsonSchema, descriptor.ParameterSchema).Should().BeTrue();
            function.AdditionalProperties[ToolDescriptor.RiskProperty].Should().Be(descriptor.Risk);
        }

        provider.Describe().Single(d => d.Name == BuiltInTools.HttpFetch).Timeout.Should().Be(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task Http_fetch_returns_the_page_of_an_allowed_host_through_the_guarded_factory()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/guide", "<p>Hello</p>");
        await using var services = Services(web);

        var result = (JsonElement)(await CallAsync(All(), BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/guide")))!;

        (result.GetProperty("status").GetInt32(), result.GetProperty("content").GetString(), result.GetProperty("truncated").GetBoolean(), result.GetProperty("content_type").GetString())
            .Should().Be((200, "<p>Hello</p>", false, "text/html"));
        web.Requests.Should().ContainSingle().Which.ThroughGuard.Should().BeTrue();
    }

    [Theory]
    [InlineData("https://evil.example.net/steal")]
    [InlineData("https://example.com/")]
    [InlineData("https://docs.example.com.evil.net/")]
    public async Task Http_fetch_refuses_a_host_outside_the_allow_list_without_a_request(string url)
    {
        var web = new ScriptedWeb();
        var audit = Substitute.For<IAuditWriter>();
        await using var services = Services(web, audit);
        var context = Context(services);

        var call = () => CallAsync(All(), BuiltInTools.HttpFetch, context, ("url", url));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.host_not_allowed");
        web.Requests.Should().BeEmpty();
        await audit.Received(1).WriteAsync(Acme, Arg.Is<AuditRecordDraft>(d => d.Action == AuditActions.OutboundBlocked && d.Outcome == AuditOutcomes.Denied
            && d.Run == context.Run && d.Details["tool"] == BuiltInTools.HttpFetch && d.Details["call_id"] == context.CallId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Http_fetch_with_no_host_allowed_refuses_every_host()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/guide", "x");
        await using var services = Services(web);

        var call = () => CallAsync(BuiltInTools.Create(t => t.AddHttpFetch(_ => { })), BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/guide"));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.host_not_allowed");
        web.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.8/admin")]
    [InlineData("https://[::1]/")]
    [InlineData("http://203.0.113.10/")]
    public async Task Http_fetch_refuses_a_blocked_address_through_the_real_guard(string url)
    {
        var audit = Substitute.For<IAuditWriter>();
        await using var services = Services(audit: audit);

        var call = () => CallAsync(All(o => o.AllowedHosts.Add("*")), BuiltInTools.HttpFetch, Context(services), ("url", url));

        var refused = (await call.Should().ThrowAsync<ToolException>()).Which;
        refused.Code.Should().Be(AgentErrorCodes.OutboundBlocked);
        refused.Message.Should().Contain("outbound guard refused");
        await audit.Received(1).WriteAsync(Acme, Arg.Is<AuditRecordDraft>(d => d.Action == AuditActions.OutboundBlocked), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Http_fetch_returns_nothing_from_a_redirect_to_a_host_outside_the_allow_list()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/moved", "secret page", redirectedTo: "https://intranet.example.org/secret");
        await using var services = Services(web);

        var call = () => CallAsync(All(), BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/moved"));

        var refused = (await call.Should().ThrowAsync<ToolException>()).Which;
        refused.Code.Should().Be("http_fetch.host_not_allowed");
        refused.Message.Should().NotContain("secret page");
    }

    [Fact]
    public async Task Http_fetch_refuses_a_content_type_it_does_not_return()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/logo", "PNG", "image/png");
        await using var services = Services(web);

        var call = () => CallAsync(All(), BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/logo"));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.content_type_refused");
    }

    [Fact]
    public async Task Http_fetch_reads_a_response_through_its_cap_and_says_it_was_cut()
    {
        var web = new ScriptedWeb().Page("https://docs.example.com/big", new string('a', 5000), "text/plain");
        await using var services = Services(web);
        var provider = All(o =>
        {
            o.AllowedHosts.Add("*.example.com");
            o.MaxResponseBytes = 1000;
        });

        var result = (JsonElement)(await CallAsync(provider, BuiltInTools.HttpFetch, Context(services), ("url", "https://docs.example.com/big")))!;

        result.GetProperty("truncated").GetBoolean().Should().BeTrue();
        result.GetProperty("content").GetString()!.Length.Should().BeLessThanOrEqualTo(1000);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a url")]
    [InlineData("ftp://docs.example.com/file")]
    [InlineData("/relative/path")]
    public async Task Http_fetch_says_what_is_wrong_with_a_url_it_cannot_fetch(string? url)
    {
        await using var services = Services(new ScriptedWeb());

        var call = () => CallAsync(All(), BuiltInTools.HttpFetch, Context(services), ("url", url));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http_fetch.invalid_url");
    }

    [Fact]
    public async Task The_file_tools_see_the_files_of_the_run_and_its_session_only()
    {
        await using var services = Services();
        var store = services.GetRequiredService<IFileStore>();
        var tools = All();
        var session = SessionId.New(TimeProvider.System);
        var run = Context(services, session: session);
        var sameSession = Context(services, session: session);
        var otherRun = Context(services);
        var otherTenant = Context(services, tenant: new("globex"), run: run.Run, session: session);

        var mine = (JsonElement)(await CallAsync(tools, BuiltInTools.FileWrite, run, ("name", "notes.md"), ("content", "# Notes"), ("media_type", "text/markdown")))!;
        var shared = (JsonElement)(await CallAsync(tools, BuiltInTools.FileWrite, sameSession, ("name", "earlier.txt"), ("content", "from an earlier run")))!;
        var foreign = (JsonElement)(await CallAsync(tools, BuiltInTools.FileWrite, otherRun, ("name", "other.txt"), ("content", "another run's")))!;
        var stranger = (JsonElement)(await CallAsync(tools, BuiltInTools.FileWrite, otherTenant, ("name", "globex.txt"), ("content", "another tenant's")))!;

        var listed = (JsonElement)(await CallAsync(tools, BuiltInTools.FileList, run))!;
        listed.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().BeEquivalentTo(["notes.md", "earlier.txt"]);

        var read = (JsonElement)(await CallAsync(tools, BuiltInTools.FileRead, run, ("file_id", mine.GetProperty("file_id").GetString())))!;
        (read.GetProperty("content").GetString(), read.GetProperty("media_type").GetString(), read.GetProperty("truncated").GetBoolean()).Should().Be(("# Notes", "text/markdown", false));
        ((JsonElement)(await CallAsync(tools, BuiltInTools.FileRead, run, ("file_id", shared.GetProperty("file_id").GetString())))!).GetProperty("content").GetString()
            .Should().Be("from an earlier run");

        foreach (var hidden in new[] { foreign, stranger })
        {
            var call = () => CallAsync(tools, BuiltInTools.FileRead, run, ("file_id", hidden.GetProperty("file_id").GetString()));
            (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("file.not_found", "another run's or tenant's file is one that does not exist");
        }

        var record = await store.GetAsync(ToolCalls.Acme, FileId.Parse(mine.GetProperty("file_id").GetString()!), Ct);
        (record!.Run, record.Session, record.Origin, record.SizeBytes).Should().Be((run.Run, session, FileOrigin.Tool, 7L));
    }

    [Fact]
    public async Task File_read_cuts_a_file_to_its_limit_and_refuses_a_binary_one()
    {
        await using var services = Services();
        var store = services.GetRequiredService<IFileStore>();
        var context = Context(services);
        var tools = BuiltInTools.Create(t => t.AddFileRead(maxBytes: 4));
        var text = await store.WriteAsync(Acme, new NewFile { Name = "long.txt", MediaType = "text/plain", Run = context.Run, CreatedAt = DateTimeOffset.UnixEpoch },
            new MemoryStream("abcdefgh"u8.ToArray()), Ct);
        var image = await store.WriteAsync(Acme, new NewFile { Name = "logo.png", MediaType = "image/png", Run = context.Run, CreatedAt = DateTimeOffset.UnixEpoch },
            new MemoryStream([1, 2, 3]), Ct);

        var read = (JsonElement)(await CallAsync(tools, BuiltInTools.FileRead, context, ("file_id", text.Id.Value)))!;
        (read.GetProperty("content").GetString(), read.GetProperty("truncated").GetBoolean()).Should().Be(("abcd", true));

        var binary = () => CallAsync(tools, BuiltInTools.FileRead, context, ("file_id", image.Id.Value));
        (await binary.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("file.not_text");
        var nonsense = () => CallAsync(tools, BuiltInTools.FileRead, context, ("file_id", "  "));
        (await nonsense.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("file.not_found");
    }

    [Theory]
    [InlineData("", "text", null, "file.invalid_name")]
    [InlineData("bad\u0001name", "text", null, "file.invalid_name")]
    [InlineData("ok.txt", null, null, "file.invalid_content")]
    [InlineData("ok.bin", "text", "application/octet-stream", "file.not_text")]
    public async Task File_write_says_what_is_wrong_and_writes_nothing(string name, string? content, string? mediaType, string code)
    {
        await using var services = Services();
        var context = Context(services);

        var call = () => CallAsync(All(), BuiltInTools.FileWrite, context, ("name", name), ("content", content), ("media_type", mediaType));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be(code);
        (await services.GetRequiredService<IFileStore>().ListAsync(Acme, new FileQuery { Run = context.Run }, Ct)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task File_write_passes_on_the_stores_limit_as_the_tools_failure()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Files.MaxFileBytes = 4);
        await using var provider = services.BuildServiceProvider();

        var call = () => CallAsync(All(), BuiltInTools.FileWrite, Context(provider), ("name", "big.txt"), ("content", "too long for the limit"));

        (await call.Should().ThrowAsync<ToolException>()).Which.Code.Should().Be(AgentErrorCodes.FileLimitExceeded);
    }

    [Fact]
    public async Task A_built_in_tool_refuses_a_call_made_outside_the_tool_pipeline()
    {
        var functions = await All().CreateToolsAsync(new ToolActivationContext(Acme, RunId.New(TimeProvider.System), "assistant", null, new ServiceCollection().BuildServiceProvider()), Ct);

        foreach (var function in functions)
        {
            var call = async () => await function.InvokeAsync(new AIFunctionArguments(), Ct);
            (await call.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("ToolContext");
        }
    }

    [Fact]
    public void None_is_registered_unless_asked_for()
    {
        var plain = new ServiceCollection();
        plain.AddPrismAgents();
        using (var services = plain.BuildServiceProvider())
        {
            services.GetServices<IToolProvider>().Should().NotContain(p => p.Name == BuiltInTools.ProviderName);
        }

        var chosen = new ServiceCollection();
        chosen.AddPrismAgents().AddBuiltInTools(t => t.AddFileRead()).AddBuiltInTools(t => t.AddHttpFetch(o => o.AllowedHosts.Add("docs.example.com")));
        using (var services = chosen.BuildServiceProvider())
        {
            var provider = services.GetServices<IToolProvider>().Should().ContainSingle(p => p.Name == BuiltInTools.ProviderName).Subject;
            provider.Describe().Select(d => d.Name).Should().Equal(BuiltInTools.FileRead, BuiltInTools.HttpFetch);
            services.GetRequiredService<BuiltInToolProvider>().Should().BeSameAs(provider);
        }

        BuiltInTools.Create(_ => { }).Describe().Should().BeEmpty();
        new Definition.AgentBuilder("plain").WithInstructions("Answer.").UseModel("scripted/m").Build().Tools.Should().BeEmpty("no agent has a built-in tool it did not add");
    }

    [Fact]
    public void A_tool_added_with_settings_that_cannot_work_is_refused_when_it_is_added()
    {
        var size = () => BuiltInTools.Create(t => t.AddHttpFetch(o => o.MaxResponseBytes = 0));
        var time = () => BuiltInTools.Create(t => t.AddHttpFetch(o => o.Timeout = TimeSpan.Zero));
        var read = () => BuiltInTools.Create(t => t.AddFileRead(0));

        size.Should().Throw<ArgumentOutOfRangeException>();
        time.Should().Throw<ArgumentOutOfRangeException>();
        read.Should().Throw<ArgumentOutOfRangeException>();
    }
}
