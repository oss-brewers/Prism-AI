using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Sandbox;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

[assembly: PrismRagPlugin(typeof(PrismRag.Platform.Tests.SandboxesPlugin))]

namespace PrismRag.Platform.Tests;

/// <summary>Two sandbox providers for the sandbox configuration: <c>alpha</c>, with settings, and <c>beta</c>, without.</summary>
public sealed class SandboxesPlugin : IPrismRagPlugin
{
    public const string PluginId = "tests.sandboxes";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "Test sandboxes",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.Sandbox],
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddCodeSandbox<AlphaSandbox>("alpha").AddCodeSandbox<BetaSandbox>("beta");
    }
}

/// <summary>What the test sandboxes answer, and the requests they were given.</summary>
public sealed class SandboxScript
{
    public SandboxResult Result { get; set; } = new(0, "ok\n", string.Empty);

    public Exception? Failure { get; set; }

    public ConcurrentQueue<(string Provider, SandboxRequest Request)> Requests { get; } = new();

    public Task<SandboxResult> AnswerAsync(string provider, SandboxRequest request)
    {
        Requests.Enqueue((provider, request));
        return Failure is { } failure ? Task.FromException<SandboxResult>(failure) : Task.FromResult(Result);
    }
}

/// <summary>A provider with two languages, two capabilities and settings of every kind the forms use, one of them a secret.</summary>
public sealed class AlphaSandbox(SandboxScript script) : ICodeSandbox
{
    public SandboxDescriptor Descriptor { get; } = new()
    {
        Id = "sandbox.alpha",
        DisplayName = "Alpha",
        Languages = ["javascript", "python"],
        Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.NetworkAccess,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["endpoint"],"properties":{
              "endpoint":{"type":"string"},
              "token":{"type":"string","writeOnly":true},
              "timeout":{"type":"integer","minimum":1,"maximum":60},
              "ratio":{"type":"number"},
              "verbose":{"type":"boolean"},
              "mode":{"type":"string","enum":["fast","safe"]},
              "tags":{"type":"array"},
              "extra":{"type":"object"},
              "anything":{}}}
            """),
    };

    public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken) => script.AnswerAsync("alpha", request);

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy);
}

/// <summary>A provider that names no language and has no settings.</summary>
public sealed class BetaSandbox(SandboxScript script) : ICodeSandbox
{
    public SandboxDescriptor Descriptor { get; } = new() { Id = "sandbox.beta", DisplayName = "Beta", Languages = [] };

    public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken) => script.AnswerAsync("beta", request);

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy);
}

/// <summary>
/// The sandbox configuration of the admin console (FR-ADM-004, FR-TOOL-021): the providers, where the selection comes
/// from, its settings with their secrets in the secret store, the check of settings against a provider's schema, and the
/// test that runs a trivial script.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SandboxAdministrationTests : IDisposable
{
    private const string Mask = SandboxConfiguration.SecretMask;

    private readonly InMemorySecretStore _secrets = new();
    private readonly MemorySettings _settings = new();
    private readonly SandboxScript _script = new();
    private readonly List<ServiceProvider> _providers = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _secrets.Dispose();
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }
    }

    [Fact]
    public async Task The_providers__are_listed_by_key__with_their_languages_capabilities_and_schema__and_which_runs_code()
    {
        var admin = Admin(configured: "beta");

        var providers = await admin.ProvidersAsync(Cancellation);

        providers.Select(provider => provider.Key).Should().Equal("alpha", "beta");
        var alpha = providers[0];
        alpha.PluginId.Should().Be(SandboxesPlugin.PluginId);
        alpha.DisplayName.Should().Be("Alpha");
        alpha.Languages.Should().Equal("javascript", "python");
        alpha.Capabilities.Should().Equal("fileInput", "networkAccess");
        alpha.Schema.GetProperty("required")[0].GetString().Should().Be("endpoint");
        alpha.Selected.Should().BeFalse();
        providers[1].Capabilities.Should().BeEmpty();
        providers[1].Selected.Should().BeTrue();
    }

    [Fact]
    public async Task The_selection__comes_from_the_settings__else_the_deployment__else_nowhere()
    {
        (await Admin().GetAsync(Cancellation)).Should().BeEquivalentTo(new { Provider = (string?)null, Source = "none" });
        (await Admin(configured: "none").GetAsync(Cancellation)).Should().BeEquivalentTo(new { Provider = (string?)null, Source = "none" });
        var configured = Admin(configured: "beta");
        (await configured.GetAsync(Cancellation)).Should().BeEquivalentTo(new { Provider = "beta", Source = "configuration" });

        var saved = await configured.SaveAsync(new SaveSandboxConfigurationRequest(" alpha ") { Settings = Json("""{"endpoint":"http://alpha"}""") }, Cancellation);

        saved.Value.Should().BeEquivalentTo(new { Provider = "alpha", Source = "settings" });
        saved.Value.Settings.GetProperty("endpoint").GetString().Should().Be("http://alpha");
        (await configured.SaveAsync(new SaveSandboxConfigurationRequest("none"), Cancellation)).Value.Should().BeEquivalentTo(new { Provider = (string?)null, Source = "none" });
        (await configured.SaveAsync(new SaveSandboxConfigurationRequest(string.Empty), Cancellation)).Value.Should().BeEquivalentTo(new { Provider = "beta", Source = "configuration" });
        (await configured.GetAsync(Cancellation)).Settings.EnumerateObject().Should().BeEmpty("a provider of the deployment's has no saved settings");
    }

    [Fact]
    public async Task A_secret__is_kept_in_the_secret_store__shown_masked__kept_when_given_masked__replaced__and_deleted_when_left_out()
    {
        var admin = Admin();

        var first = await admin.SaveAsync(Request("""{"endpoint":"http://alpha","token":"first-value","timeout":5,"ratio":0.5,"verbose":true,"mode":"fast","tags":[1],"extra":{},"anything":3}"""), Cancellation);

        first.Value.Settings.GetProperty("token").GetString().Should().Be(Mask);
        first.Value.Settings.GetProperty("endpoint").GetString().Should().Be("http://alpha");
        first.Value.Settings.GetProperty("timeout").GetInt32().Should().Be(5);
        var reference = StoredReference("token");
        (await _secrets.RevealAsync(new SecretRef(reference), Cancellation)).Should().Be("first-value");

        await admin.SaveAsync(Request("""{"endpoint":"http://other","token":"********"}"""), Cancellation);
        StoredReference("token").Should().Be(reference, "a masked secret keeps the one saved");
        Stored()["endpoint"]!.GetValue<string>().Should().Be("http://other");

        await admin.SaveAsync(Request("""{"endpoint":"http://other","token":{"key":"second"}}"""), Cancellation);
        var second = StoredReference("token");
        second.Should().NotBe(reference);
        (await _secrets.RevealAsync(new SecretRef(second), Cancellation)).Should().Be("""{"key":"second"}""", "a secret that is no text is kept as its JSON");
        await FluentActions.Awaiting(() => _secrets.RevealAsync(new SecretRef(reference), Cancellation)).Should().ThrowAsync<Exception>("the secret it replaced is deleted");

        await admin.SaveAsync(Request("""{"endpoint":"http://other","token":null}"""), Cancellation);
        Stored().ContainsKey("token").Should().BeFalse();
        await FluentActions.Awaiting(() => _secrets.RevealAsync(new SecretRef(second), Cancellation)).Should().ThrowAsync<Exception>("a secret the settings no longer name is deleted");
    }

    [Fact]
    public async Task A_masked_secret_with_none_saved__is_left_out()
    {
        var admin = Admin();

        await admin.SaveAsync(Request("""{"endpoint":"http://alpha","token":"********"}"""), Cancellation);

        Stored().ContainsKey("token").Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"timeout":5}""", "endpoint", "It is required.")]
    [InlineData("""{"endpoint":"e","unknown":1}""", "unknown", "The provider has no such setting.")]
    [InlineData("""{"endpoint":3}""", "endpoint", "It is a string.")]
    [InlineData("""{"endpoint":"e","timeout":"5"}""", "timeout", "It is a integer.")]
    [InlineData("""{"endpoint":"e","timeout":1.5}""", "timeout", "It is a integer.")]
    [InlineData("""{"endpoint":"e","timeout":0}""", "timeout", "It is at least 1.")]
    [InlineData("""{"endpoint":"e","timeout":61}""", "timeout", "It is at most 60.")]
    [InlineData("""{"endpoint":"e","ratio":"x"}""", "ratio", "It is a number.")]
    [InlineData("""{"endpoint":"e","verbose":"yes"}""", "verbose", "It is a boolean.")]
    [InlineData("""{"endpoint":"e","mode":"slow"}""", "mode", "It is one of \"fast\", \"safe\".")]
    [InlineData("""{"endpoint":"e","tags":{}}""", "tags", "It is a array.")]
    [InlineData("""{"endpoint":"e","extra":[]}""", "extra", "It is a object.")]
    public async Task Settings_that_break_the_schema__are_refused_with_the_setting_and_why(string settings, string field, string why)
    {
        var refused = await Admin().SaveAsync(Request(settings), Cancellation);

        refused.Error.Code.Should().Be(SandboxErrorCodes.Invalid);
        ((ValidationError)refused.Error).Errors.Should().ContainKey(field).WhoseValue.Should().Equal(why);
        Stored().Should().BeEmpty("nothing is saved");
    }

    [Theory]
    [InlineData("""{"endpoint":"e","timeout":1,"ratio":-2.5,"verbose":false,"mode":"safe","token":7}""")]
    [InlineData("""{"endpoint":"e","timeout":60}""")]
    public async Task Settings_within_the_schema__are_saved(string settings) =>
        (await Admin().SaveAsync(Request(settings), Cancellation)).IsSuccess.Should().BeTrue();

    [Fact]
    public async Task An_unknown_provider__or_settings_that_are_no_object__are_refused()
    {
        var admin = Admin();

        var unknown = await admin.SaveAsync(new SaveSandboxConfigurationRequest("gamma"), Cancellation);
        var array = await admin.SaveAsync(new SaveSandboxConfigurationRequest("alpha") { Settings = Json("[1]") }, Cancellation);
        var nothing = await admin.SaveAsync(new SaveSandboxConfigurationRequest("beta") { Settings = Json("null") }, Cancellation);

        unknown.Error.Code.Should().Be(SandboxErrorCodes.UnknownProvider);
        unknown.Error.Message.Should().Be("No sandbox provider is registered as 'gamma': enable the plugin that provides it.");
        array.Error.Code.Should().Be(SandboxErrorCodes.Invalid);
        ((ValidationError)array.Error).Errors["settings"].Should().Equal("The settings are a JSON object.");
        nothing.Value.Provider.Should().Be("beta", "null settings are none");
    }

    [Theory]
    [InlineData("sandbox.provider")]
    [InlineData("sandbox.settings")]
    public async Task A_setting_the_store_refuses__is_the_answer(string failing)
    {
        _settings.Refuses = failing;

        var saved = await Admin().SaveAsync(Request("""{"endpoint":"e"}"""), Cancellation);

        saved.Error.Code.Should().Be("settings.refused");
    }

    [Fact]
    public async Task The_saved_selection__is_tested_in_its_first_language__with_its_settings_and_secrets()
    {
        var admin = Admin();
        await admin.SaveAsync(Request("""{"endpoint":"http://alpha","token":"the-value","timeout":5}"""), Cancellation);

        var tested = await admin.TestAsync(new TestSandboxRequest(), Cancellation);

        tested.Value.Should().BeEquivalentTo(new { Succeeded = true, Provider = "alpha", Language = "javascript", Output = "ok\n", Error = (string?)null });
        var (provider, request) = _script.Requests.Single();
        provider.Should().Be("alpha");
        request.Language.Should().Be("javascript");
        request.Code.Should().Be("console.log(\"ok\")");
        request.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        request.Settings.Should().Contain(new KeyValuePair<string, string>("token", "the-value")).And.Contain(new KeyValuePair<string, string>("timeout", "5"));
    }

    [Theory]
    [InlineData("python", "print(\"ok\")")]
    [InlineData("PYTHON", "print(\"ok\")")]
    [InlineData("ruby", "print ok")]
    public async Task A_language_asked_for__runs_its_script(string language, string script)
    {
        var admin = Admin(configured: "alpha");

        var tested = await admin.TestAsync(new TestSandboxRequest { Language = language }, Cancellation);

        tested.Value.Language.Should().Be(language);
        _script.Requests.Single().Request.Code.Should().Be(script);
    }

    [Fact]
    public async Task A_provider_not_selected__is_tested_with_none_of_the_saved_settings__in_python_when_it_names_no_language()
    {
        var admin = Admin();
        await admin.SaveAsync(Request("""{"endpoint":"http://alpha","token":"the-value"}"""), Cancellation);

        var tested = await admin.TestAsync(new TestSandboxRequest { Provider = " beta " }, Cancellation);

        tested.Value.Provider.Should().Be("beta");
        tested.Value.Language.Should().Be("python");
        _script.Requests.Single().Request.Settings.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_not_saved_yet__are_tested__a_masked_secret_taking_the_saved_one_of_the_selected_provider_only()
    {
        var admin = Admin();
        await admin.SaveAsync(Request("""{"endpoint":"http://alpha","token":"the-value"}"""), Cancellation);

        await admin.TestAsync(new TestSandboxRequest { Settings = Json("""{"endpoint":"http://new","token":"********"}""") }, Cancellation);
        await admin.TestAsync(new TestSandboxRequest { Provider = "beta", Settings = Json("""{"token":"********","depth":2}""") }, Cancellation);
        var refused = await admin.TestAsync(new TestSandboxRequest { Settings = Json("\"text\"") }, Cancellation);

        var requests = _script.Requests.ToList();
        requests[0].Request.Settings.Should().BeEquivalentTo(new Dictionary<string, string> { ["endpoint"] = "http://new", ["token"] = "the-value" });
        requests[1].Request.Settings.Should().BeEquivalentTo(new Dictionary<string, string> { ["depth"] = "2" });
        ((ValidationError)refused.Error).Errors["settings"].Should().Equal("The settings are a JSON object.");
        Stored()["endpoint"]!.GetValue<string>().Should().Be("http://alpha", "a test saves nothing");
    }

    [Fact]
    public async Task Nothing_selected__or_an_unknown_provider__cannot_be_tested()
    {
        var admin = Admin();

        var nothing = await admin.TestAsync(new TestSandboxRequest { Provider = "  " }, Cancellation);
        var unknown = await admin.TestAsync(new TestSandboxRequest { Provider = "gamma" }, Cancellation);

        nothing.Error.Code.Should().Be(SandboxErrorCodes.NotConfigured);
        nothing.Error.Message.Should().Be("No sandbox is selected: choose a provider to test.");
        unknown.Error.Code.Should().Be(SandboxErrorCodes.UnknownProvider);
        _script.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_test_that_fails__says_why()
    {
        var admin = Admin(configured: "beta");
        var noise = new string('a', 100) + new string('b', 500);

        _script.Result = new SandboxResult(1, string.Empty, noise);
        var exited = (await admin.TestAsync(new TestSandboxRequest(), Cancellation)).Value;
        _script.Result = new SandboxResult(0, "fine", "short");
        var silent = (await admin.TestAsync(new TestSandboxRequest(), Cancellation)).Value;
        _script.Result = new SandboxResult(0, "ok", string.Empty) { TimedOut = true };
        var late = (await admin.TestAsync(new TestSandboxRequest(), Cancellation)).Value;
        _script.Failure = new InvalidOperationException("The daemon is away.");
        var thrown = (await admin.TestAsync(new TestSandboxRequest(), Cancellation)).Value;

        exited.Should().BeEquivalentTo(new { Succeeded = false, Error = "The script exited with 1: " + new string('b', 500) });
        silent.Should().BeEquivalentTo(new { Succeeded = false, Output = "fine", Error = "The script exited with 0: short" });
        late.Should().BeEquivalentTo(new { Succeeded = false, Error = "The script did not finish in 30 seconds." });
        thrown.Should().BeEquivalentTo(new { Succeeded = false, Provider = "beta", Language = "python", Output = string.Empty, Error = "The daemon is away." });
    }

    [Fact]
    public async Task A_test_cancelled_by_its_caller__is_cancelled()
    {
        var admin = Admin(configured: "beta");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _script.Failure = new OperationCanceledException(cancelled.Token);

        await FluentActions.Awaiting(() => admin.TestAsync(new TestSandboxRequest(), cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static SaveSandboxConfigurationRequest Request(string settings) => new("alpha") { Settings = Json(settings) };

    private JsonObject Stored() => (JsonObject)JsonNode.Parse(_settings.Get(SandboxSettings.Settings))!;

    private string StoredReference(string name) => Stored()[name]![SandboxSettings.SecretProperty]!.GetValue<string>();

    private SandboxAdministration Admin(string? configured = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal) { ["PrismRag:Plugins:Load:Enabled:0"] = SandboxesPlugin.PluginId };
        if (configured is not null)
        {
            values[PortSelectionOptions.SettingPath(PortId.Sandbox)] = configured;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        var registry = PluginHost.Load(services, configuration, new HostingEnvironment { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(SandboxesPlugin).Assembly), PluginLoadOptions.FromConfiguration(configuration));
        services.AddSingleton(registry);
        services.AddSingleton(PortSelectionOptions.FromConfiguration(configuration));
        services.AddSingleton<ISettings>(_settings);
        services.AddSingleton<ISecretStore>(_secrets);
        services.AddSingleton(_script);
        services.AddSandboxAccess();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return new SandboxAdministration(provider.GetRequiredService<SandboxAccess>(), _settings, provider, new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero)));
    }

    /// <summary>Settings in memory, which refuse the one a test names.</summary>
    private sealed class MemorySettings : ISettings
    {
        private readonly ConcurrentDictionary<string, object?> _values = new(StringComparer.Ordinal);

        public string? Refuses { get; set; }

        public T Get<T>(SettingKey<T> key) => _values.TryGetValue(key.Name, out var value) ? (T)value! : key.Default;

        public Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken) => Task.FromResult(Get(key));

        public Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken)
        {
            if (key.Name == Refuses)
            {
                return Task.FromResult(Result.Failure(Error.Validation("settings.refused", "The store refused it.")));
            }

            _values[key.Name] = value;
            return Task.FromResult(Result.Success());
        }
    }
}
