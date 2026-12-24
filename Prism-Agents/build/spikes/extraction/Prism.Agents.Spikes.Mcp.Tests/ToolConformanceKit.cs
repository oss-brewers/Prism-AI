using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Agents.Spikes.Tools;
using Prism.Agents.Tenancy;

// Lifted from Prism-RAG tests/PrismRag.Conformance: TCK-TOOL (AgentToolConformanceTests.cs, the tool kit only; the web search kit in the same
// file is not a part of this spike), the base of every kit (ConformanceFixture.cs, ConformanceFixture and ConformanceTests only) and
// ScriptedHttpRequest (ProviderHttpScript.cs, the record only). What changed is marked "Spike:".
namespace Prism.Agents.Spikes.Mcp.Tests;

/// <summary>
/// The base of the fixture a plugin's test project supplies to a conformance kit. The fixture creates the
/// implementation under test and whatever it runs on (a container, a temporary folder), once per test class.
/// </summary>
public abstract class ConformanceFixture : IAsyncLifetime
{
    /// <summary>
    /// Lets time pass for a case that waits for a lease or a delay to run out. A fixture whose implementation
    /// reads a fake clock moves that clock; the default waits for real.
    /// </summary>
    public virtual Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken) => Task.Delay(duration, cancellationToken);

    /// <inheritdoc />
    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <inheritdoc />
    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
/// <summary>What every conformance kit shares.</summary>
/// <typeparam name="TFixture">The fixture of the kit.</typeparam>
public abstract class ConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ConformanceFixture
{
    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture ?? throw new ArgumentNullException(nameof(fixture));

    /// <summary>The cancellation token of the running test.</summary>
    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>A name no other test uses, so that tests that share a fixture do not see one another's data.</summary>
    // Spike: Prism-RAG's IdFactory became Guid.CreateVersion7.
    protected static string Unique(string prefix) => $"{prefix}-{Guid.CreateVersion7():N}";

    /// <summary>Skips the running test unless the implementation declares the capability.</summary>
    protected static void Requires<TCapability>(TCapability declared, TCapability required)
        where TCapability : struct, Enum =>
        Assert.SkipUnless(declared.HasFlag(required), $"The implementation does not declare the capability {required}.");
}

/// <summary>A request the scripted server received.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The path, without the query.</param>
/// <param name="Body">The body as text.</param>
/// <param name="Headers">The headers, by name in any case.</param>
public sealed record ScriptedHttpRequest(string Method, string Path, string Body, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The query string, with its leading '?', or empty.</summary>
    public string Query { get; init; } = string.Empty;
}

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
    // Spike: IAgentToolProvider became IToolProvider.
    public abstract IToolProvider Provider { get; }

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
        // Spike: the workspace became a tenant, and the run WP-0.3's RunId.
        public override TenantId Tenant { get; } = TenantId.Parse("tenant-kit");

        public override RunId? Run { get; } = RunId.New(TimeProvider.System);

        public override UserId? User => null;

        public override JsonElement? Settings => fixture.Settings(tool);

        public override HttpClient HttpClient => fixture.Client ?? throw new InvalidOperationException("The fixture gives the tools no client: a tool that calls out declares one.");

        // Spike: "public override ICodeSandbox? Sandbox => null;" removed with the member (see ToolProvider.cs of the tool spike).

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
            descriptor.ParameterSchema.GetProperty("type").GetString().Should().Be("object", $"the parameters of {descriptor.Name} are an object");
            // Spike: ParameterSchema is a JsonElement, not a JsonSchemaDocument (".Root" dropped twice); the assertion that the settings schema
            // is an object is removed, since WP-1.1's ToolDescriptor has no settings schema. The risk class it requires instead is not checked.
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
            if (descriptor.ParameterSchema.TryGetProperty("required", out var required))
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
