using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>A call of one tool with its arguments, as the kit makes it.</summary>
/// <param name="Tool">The tool's name.</param>
/// <param name="Arguments">Its arguments.</param>
public sealed record ToolKitCall(string Tool, IReadOnlyDictionary<string, object?> Arguments);

/// <summary>What a tool provider is tested with: its settings and credentials, the calls that must succeed offline, and those that must be refused.</summary>
public abstract class AgentToolFixture : ConformanceFixture
{
    /// <summary>The header the kit's client adds to every request, so that a call made with another client is seen.</summary>
    public const string KitHeader = "X-PrismRag-Kit";

    /// <summary>The provider under test.</summary>
    public abstract IAgentToolProvider Provider { get; }

    /// <summary>Calls that succeed against the fixture's scripted services; at least one.</summary>
    public abstract IReadOnlyList<ToolKitCall> ValidCalls { get; }

    /// <summary>Calls with missing or wrong arguments, which must give a message or an argument error.</summary>
    public virtual IReadOnlyList<ToolKitCall> InvalidCalls => [];

    /// <summary>The credentials revealed to the tools, by kind; their values must never appear in a result.</summary>
    public virtual IReadOnlyDictionary<string, string> Credentials { get; } = new Dictionary<string, string>();

    /// <summary>The client of the activation, which must be the only one a tool calls out with; null for a tool that does not.</summary>
    public virtual HttpClient? Client => null;

    /// <summary>The requests the fixture's scripted services received, when the tools call out.</summary>
    public virtual IReadOnlyList<ScriptedHttpRequest> Requests => [];

    /// <summary>The settings of a tool in its activation.</summary>
    public virtual JsonElement? Settings(string tool) => null;

    /// <summary>A service of the activation, such as the retrieval service.</summary>
    public virtual object? Service(Type serviceType) => null;

    /// <summary>The activation context the kit makes the tools with.</summary>
    public ToolActivationContext Context(string tool) => new KitContext(this, tool);

    private sealed class KitContext(AgentToolFixture fixture, string tool) : ToolActivationContext
    {
        public override WorkspaceId Workspace { get; } = WorkspaceId.New();

        public override RunId? Run { get; } = RunId.New();

        public override UserId? User => null;

        public override JsonElement? Settings => fixture.Settings(tool);

        public override HttpClient HttpClient => fixture.Client ?? throw new InvalidOperationException("The fixture gives the tools no client: a tool that calls out declares one.");

        public override ICodeSandbox? Sandbox => null;

        public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => new(fixture.Credentials.GetValueOrDefault(kind));

        public override object? GetService(Type serviceType) => fixture.Service(serviceType);
    }
}

/// <summary>
/// <c>TCK-TOOL</c> (design document 03, section 10): what every agent tool provider must do. Each tool it describes has a
/// name a model can call, a description and an object schema, and is made for an activation with that name and its
/// required parameters; valid calls return a result that holds no credential value; wrong calls return a message or an
/// argument error, nothing else; and every outbound call goes through the activation's guarded client.
/// </summary>
public abstract partial class AgentToolConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : AgentToolFixture
{
    [Fact]
    public void Descriptors__each_has_a_callable_name_a_description_and_object_schemas()
    {
        var descriptors = Fixture.Provider.Describe();

        descriptors.Should().NotBeEmpty();
        descriptors.Select(descriptor => descriptor.Name).Should().OnlyHaveUniqueItems();
        foreach (var descriptor in descriptors)
        {
            ToolName().IsMatch(descriptor.Name).Should().BeTrue($"'{descriptor.Name}' is a name a model can call");
            descriptor.Description.Should().NotBeNullOrWhiteSpace();
            descriptor.ParameterSchema.Root.GetProperty("type").GetString().Should().Be("object", $"the parameters of {descriptor.Name} are an object");
            descriptor.SettingsSchema.Root.ValueKind.Should().Be(JsonValueKind.Object);
        }
    }

    [Fact]
    public async Task Each_described_tool__is_made_for_an_activation__with_its_name_and_its_required_parameters()
    {
        foreach (var descriptor in Fixture.Provider.Describe())
        {
            var tools = await Fixture.Provider.CreateToolsAsync(Fixture.Context(descriptor.Name), Cancellation);
            var function = tools.OfType<AIFunction>().Should().ContainSingle(tool => tool.Name == descriptor.Name, $"the provider makes {descriptor.Name}").Subject;
            var properties = function.JsonSchema.TryGetProperty("properties", out var made) ? made.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal) : [];
            if (descriptor.ParameterSchema.Root.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray().Select(item => item.GetString()!))
                {
                    properties.Should().Contain(name, $"{descriptor.Name} takes the parameter its descriptor requires");
                }
            }
        }
    }

    [Fact]
    public async Task Valid_calls__return_a_result__that_holds_no_credential_value()
    {
        Fixture.ValidCalls.Should().NotBeEmpty();
        foreach (var call in Fixture.ValidCalls)
        {
            var text = await CallAsync(call);
            text.Should().NotBeNullOrWhiteSpace($"{call.Tool} returns a result");
            foreach (var secret in Fixture.Credentials.Values)
            {
                text.Should().NotContain(secret, $"{call.Tool} returns no credential");
            }
        }
    }

    [Fact]
    public async Task Wrong_calls__return_a_message_or_an_argument_error__never_another_failure()
    {
        foreach (var call in Fixture.InvalidCalls)
        {
            try
            {
                (await CallAsync(call)).Should().NotBeNullOrWhiteSpace($"{call.Tool} says what is wrong");
            }
            catch (ArgumentException)
            {
                // An argument error is how a tool may refuse a call; the model is told of it.
            }
        }
    }

    [Fact]
    public async Task Outbound_calls__go_through_the_activations_client()
    {
        if (Fixture.Client is null)
        {
            return;
        }

        var before = Fixture.Requests.Count;
        foreach (var call in Fixture.ValidCalls)
        {
            await CallAsync(call);
        }

        var made = Fixture.Requests.Skip(before).ToList();
        made.Should().NotBeEmpty("the valid calls call out");
        made.Should().OnlyContain(request => request.Headers.ContainsKey(AgentToolFixture.KitHeader), "every call goes through the activation's client, which the SSRF guard holds");
    }

    private async Task<string> CallAsync(ToolKitCall call)
    {
        var tools = await Fixture.Provider.CreateToolsAsync(Fixture.Context(call.Tool), Cancellation);
        var function = tools.OfType<AIFunction>().Single(tool => tool.Name == call.Tool);
        var result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments.ToDictionary(argument => argument.Key, argument => argument.Value)), Cancellation);
        return result switch
        {
            null => string.Empty,
            string text => text,
            JsonElement json => json.ValueKind == JsonValueKind.String ? json.GetString()! : json.GetRawText(),
            _ => JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions),
        };
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ToolName();
}

/// <summary>The wire of a web search provider's API, which a fixture scripts.</summary>
public interface IWebSearchWire
{
    /// <summary>The requests the API received.</summary>
    IReadOnlyList<ScriptedHttpRequest> Requests { get; }

    /// <summary>Forgets the requests and the scripted answers.</summary>
    void Reset();

    /// <summary>The next search answers with these results, best first.</summary>
    void Results(IReadOnlyList<(string Title, string Url, string Snippet)> results);

    /// <summary>The next search fails with the status.</summary>
    void Error(int status, TimeSpan? retryAfter = null);
}

/// <summary>What a web search provider is tested with: the provider, the wire of its API, and its key when it needs one.</summary>
public abstract class WebSearchFixture : ConformanceFixture
{
    /// <summary>The provider under test.</summary>
    public abstract IWebSearchProvider Provider { get; }

    /// <summary>The scripted API.</summary>
    public abstract IWebSearchWire Wire { get; }

    /// <summary>The key a search is given, for a provider that needs one.</summary>
    public virtual string? ApiKey => null;
}

/// <summary>
/// <c>TCK-WEBSEARCH</c> (design document 03, section 10): what every web search provider must do. It sends the query,
/// maps the results in order and no more than asked, refuses a search without the key it needs, and maps the API's
/// failures to the port exceptions of their kinds.
/// </summary>
public abstract class WebSearchConformanceTests<TFixture> : ConformanceTests<TFixture>
    where TFixture : WebSearchFixture
{
    protected WebSearchConformanceTests(TFixture fixture)
        : base(fixture) => fixture?.Wire.Reset();

    private WebSearchRequest Request(string query, int most = 10) => new(query) { MaximumResults = most, ApiKey = Fixture.ApiKey };

    [Fact]
    public void Descriptor__has_an_id_and_a_name()
    {
        Fixture.Provider.Descriptor.Id.Should().NotBeNullOrWhiteSpace();
        Fixture.Provider.Descriptor.DisplayName.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_search__sends_the_query__and_maps_the_results_in_order()
    {
        Fixture.Wire.Results([("First", "https://example.org/1", "one"), ("Second", "https://example.org/2", "two")]);

        var results = await Fixture.Provider.SearchAsync(Request("north sea ferries"), Cancellation);

        results.Select(result => (result.Title, result.Url.ToString(), result.Snippet)).Should().Equal(("First", "https://example.org/1", "one"), ("Second", "https://example.org/2", "two"));
        Uri.UnescapeDataString(Fixture.Wire.Requests[^1].Query).Should().Contain("north sea ferries");
    }

    [Fact]
    public async Task A_search__returns_no_more_than_asked()
    {
        Fixture.Wire.Results([.. Enumerable.Range(1, 8).Select(index => ($"R{index}", $"https://example.org/{index}", "s"))]);

        var results = await Fixture.Provider.SearchAsync(Request("many", most: 3), Cancellation);

        results.Select(result => result.Title).Should().Equal("R1", "R2", "R3");
    }

    [Fact]
    public async Task Failures__are_the_port_exceptions_of_their_kinds()
    {
        Fixture.Wire.Error(429, TimeSpan.FromSeconds(7));
        var throttled = () => Fixture.Provider.SearchAsync(Request("q"), Cancellation);
        (await throttled.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));

        Fixture.Wire.Error(503);
        var unavailable = () => Fixture.Provider.SearchAsync(Request("q"), Cancellation);
        await unavailable.Should().ThrowAsync<TransientPortException>();

        Fixture.Wire.Error(401);
        var refused = () => Fixture.Provider.SearchAsync(Request("q"), Cancellation);
        await refused.Should().ThrowAsync<AuthenticationPortException>();
    }

    [Fact]
    public async Task A_provider_that_needs_a_key__refuses_a_search_without_one()
    {
        if (!Fixture.Provider.Descriptor.RequiresCredential)
        {
            return;
        }

        var keyless = () => Fixture.Provider.SearchAsync(new WebSearchRequest("q"), Cancellation);

        await keyless.Should().ThrowAsync<AuthenticationPortException>();
    }
}
