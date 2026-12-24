using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Xunit;

namespace Prism.Agents.Conformance.Tools;

/// <summary><c>TCK-TOOL</c>, the suite for a tool provider (design 06, section 1; design 03, section 6; plan 03, WP-2.3): Prism-RAG's five cases,
/// carried over, and the three that Prism-Agents adds. Each tool the provider describes has a name a model can call, a description, an object
/// schema and a risk class, and is created for a run with that name and the parameters its descriptor requires; a valid call returns a result
/// that serialises and holds no credential value; a wrong call returns a message, or fails with a <see cref="ToolException"/>, a transient
/// failure or an argument error, nothing else; a call honours its cancellation; and every outbound request goes through the host's guarded
/// factory. The kit invokes a provider's functions itself, with the <see cref="ToolContext"/> the tool pipeline would bind, outside a run.</summary>
/// <typeparam name="TFixture">The provider's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract partial class ToolProviderConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ToolProviderFixture
{
    private static readonly TenantId KitTenant = new("tck-tool");

    /// <summary>The provider's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every descriptor has a callable name, a description, an object schema and a risk class, and the names are unique.</summary>
    [Fact]
    public void Each_descriptor_has_a_callable_name_a_description_an_object_schema_and_a_risk_class()
    {
        var descriptors = Fixture.Provider.Describe();

        descriptors.Should().NotBeEmpty();
        descriptors.Select(d => d.Name).Should().OnlyHaveUniqueItems();
        foreach (var descriptor in descriptors)
        {
            ToolName().IsMatch(descriptor.Name).Should().BeTrue($"'{descriptor.Name}' is a name a model can call");
            descriptor.Description.Should().NotBeNullOrWhiteSpace();
            descriptor.ParameterSchema.ValueKind.Should().Be(JsonValueKind.Object);
            descriptor.ParameterSchema.GetProperty("type").GetString().Should().Be("object", $"the parameters of {descriptor.Name} are an object");
            Enum.IsDefined(descriptor.Risk).Should().BeTrue($"{descriptor.Name} declares a risk class (TOOL-6)");
        }
    }

    /// <summary>Each described tool is created for a run, with its name and the parameters its descriptor requires.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Each_described_tool_is_created_for_a_run_with_its_name_and_its_required_parameters()
    {
        var created = await CreateAsync();
        foreach (var descriptor in Fixture.Provider.Describe())
        {
            var function = created.Should().ContainSingle(f => f.Name == descriptor.Name, $"the provider creates {descriptor.Name}").Subject;
            var properties = function.JsonSchema.TryGetProperty("properties", out var made) ? made.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal) : [];
            if (descriptor.ParameterSchema.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray().Select(r => r.GetString()!))
                {
                    properties.Should().Contain(name, $"{descriptor.Name} takes the parameter its descriptor requires");
                }
            }
        }
    }

    /// <summary>A valid call returns a result that serialises to JSON, and that holds no credential value.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Valid_calls_return_a_serialisable_result_that_holds_no_credential_value()
    {
        Fixture.ValidCalls.Should().NotBeEmpty();
        foreach (var call in Fixture.ValidCalls)
        {
            var result = await CallAsync(call, Ct);
            var text = Serialise(result, call.Tool);
            text.Should().NotBeNullOrWhiteSpace($"{call.Tool} returns a result");
            foreach (var secret in Fixture.Credentials)
            {
                text.Should().NotContain(secret, $"{call.Tool} returns no credential");
            }
        }
    }

    /// <summary>A wrong call returns a message, or fails with a <see cref="ToolException"/>, a transient failure or an argument error: a failure
    /// the pipeline can tell the model about, and never another.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Wrong_calls_return_a_message_or_a_tools_failure_never_another_failure()
    {
        foreach (var call in Fixture.InvalidCalls)
        {
            try
            {
                Serialise(await CallAsync(call, Ct), call.Tool).Should().NotBeNullOrWhiteSpace($"{call.Tool} says what is wrong");
            }
            catch (Exception exception) when (exception is ToolException or ArgumentException or HttpRequestException or TimeoutException)
            {
                // A failure the pipeline tells the model about: the tool's own message, a transient failure, or the binding of an argument.
            }
        }
    }

    /// <summary>A call whose cancellation is requested ends: it throws <see cref="OperationCanceledException"/> or returns, and never hangs.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Calls_honour_their_cancellation()
    {
        Fixture.ValidCalls.Should().NotBeEmpty();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        foreach (var call in Fixture.ValidCalls)
        {
            var attempt = async () =>
            {
                try
                {
                    await CallAsync(call, cancelled.Token);
                }
                catch (OperationCanceledException)
                {
                    // Honoured.
                }
            };

            await attempt.Should().CompleteWithinAsync(Fixture.CallTimeout, $"{call.Tool} ends when its call is cancelled");
        }
    }

    /// <summary>Every outbound request of a valid call comes through a client of the host's guarded factory (SEC-11).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Outbound_calls_go_through_the_guarded_factory()
    {
        if (!Fixture.CallsOut)
        {
            return;
        }

        var before = Fixture.Requests.Count;
        foreach (var call in Fixture.ValidCalls)
        {
            await CallAsync(call, Ct);
        }

        var made = Fixture.Requests.Skip(before).ToList();
        made.Should().NotBeEmpty("the valid calls call out");
        made.Should().OnlyContain(r => r.ThroughGuard, "every request goes through the guarded factory");
    }

    private async Task<IReadOnlyList<AIFunction>> CreateAsync() =>
        await Fixture.Provider.CreateToolsAsync(new ToolActivationContext(KitTenant, RunId.New(TimeProvider.System), "tck-tool", null, Fixture.Services), Ct) ?? [];

    private async Task<object?> CallAsync(ToolKitCall call, CancellationToken ct)
    {
        var function = (await CreateAsync()).Single(f => f.Name == call.Tool);
        var context = new ToolContext
        {
            Tenant = KitTenant,
            Session = SessionId.New(TimeProvider.System),
            Run = RunId.New(TimeProvider.System),
            Agent = "tck-tool",
            Step = 0,
            CallId = "tck-" + Guid.NewGuid().ToString("N"),
            Logger = NullLogger.Instance,
            Services = Fixture.Services,
            Cancellation = ct,
        };
        var arguments = new AIFunctionArguments(call.Arguments.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal))
        {
            Services = Fixture.Services,
            Context = new Dictionary<object, object?> { [typeof(ToolContext)] = context },
        };
        return await function.InvokeAsync(arguments, ct);
    }

    private static string Serialise(object? result, string tool)
    {
        var serialise = () => result switch
        {
            null => string.Empty,
            string text => text,
            JsonElement json => json.ValueKind == JsonValueKind.String ? json.GetString()! : json.GetRawText(),
            _ => JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions.GetTypeInfo(result.GetType())),
        };
        return serialise.Should().NotThrow($"the result of {tool} serialises, so that it can be recorded").Subject;
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ToolName();
}
