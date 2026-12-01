using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Client;
using PrismRag.Platform.Contracts;
using PrismRag.Plugins.Sandbox.Container;
using PrismRag.Plugins.Sandbox.Remote;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Plugins.Sandbox.Tests;

[CollectionDefinition(Name)]
public sealed class SandboxDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Sandbox database";
}

/// <summary>The API host with both sandbox plugins; the remote one's defaults point at a fake executor.</summary>
public sealed class SandboxHost(PostgresFixture server) : IAsyncLifetime
{
    public const string AdminEmail = "sandbox-admin@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("Not started.");

    public FakeExecutor Executor { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Executor = await FakeExecutor.StartAsync(TestContext.Current.CancellationToken);
        _host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Plugins = [typeof(ContainerSandboxPlugin).Assembly, typeof(RemoteSandboxPlugin).Assembly],
                Settings = new Dictionary<string, string?>
                {
                    ["PrismRag:Plugins:Load:Enabled:1"] = ContainerSandboxPlugin.PluginId,
                    ["PrismRag:Plugins:Load:Enabled:2"] = RemoteSandboxPlugin.PluginId,
                    ["PrismRag:Plugins:Catalogue:sandbox.remote:Languages:0"] = "script",
                },
            },
            TestContext.Current.CancellationToken);
        using var anonymous = Connect();
        await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = AdminEmail, Password = ApiTestHost.Password, DisplayName = "Admin" }, cancellationToken: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await Executor.DisposeAsync();
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> SignedInAsync(string email)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        return client;
    }

    public async Task<PrismRagClient> UserAsync()
    {
        var email = $"user-{Guid.CreateVersion7():N}@example.com";
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Register.PostAsync(new Generated.RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = "User" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        return await SignedInAsync(email);
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}

/// <summary>The sandbox configuration of the admin console (FR-ADM-004, FR-TOOL-021, FR-TOOL-022).</summary>
[Trait("Category", "Component")]
[Collection(SandboxDatabaseCollection.Name)]
public sealed class SandboxAdminTests(SandboxHost fixture) : IClassFixture<SandboxHost>
{
    [Fact]
    public async Task An_administrator_lists_the_providers__selects_one_with_its_settings__tests_it__and_code_then_runs_there()
    {
        using var admin = await fixture.SignedInAsync(SandboxHost.AdminEmail);
        var url = fixture.Executor.Address.ToString();

        var (listed, providers) = await SandboxHost.SendAsync(admin, HttpMethod.Get, "api/v1/admin/sandbox/providers");
        var (_, before) = await SandboxHost.SendAsync(admin, HttpMethod.Get, "api/v1/admin/sandbox");
        var (unknown, unknownBody) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "hosted" });
        var (invalid, invalidBody) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new { timeoutSeconds = 0, colour = "blue" } });
        var (notObject, _) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new[] { 1 } });
        var (saved, savedBody) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new { url, token = FakeExecutor.Token, timeoutSeconds = 20 } });
        var (tested, test) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { language = "script" });
        var (_, kept) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new { url, token = SandboxConfiguration.SecretMask, timeoutSeconds = 25 } });
        var (_, testedAgain) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { language = "script" });
        var (_, wrongToken) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { provider = "remote", language = "script", settings = new { url, token = "not-the-token" } });
        var (_, unsavedMasked) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { provider = "remote", language = "script", settings = new { url, token = SandboxConfiguration.SecretMask } });
        var (_, selected) = await SandboxHost.SendAsync(admin, HttpMethod.Get, "api/v1/admin/sandbox/providers");
        var sandbox = await fixture.Host.App.Services.GetRequiredService<ISandboxAccess>().GetAsync(TestContext.Current.CancellationToken);
        var ran = await sandbox!.ExecuteAsync(new SandboxRequest("script", "print ran remotely"), TestContext.Current.CancellationToken);
        var (_, settingsList) = await SandboxHost.SendAsync(admin, HttpMethod.Get, "api/v1/admin/settings");
        var (cleared, clearedBody) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "none" });
        var none = await fixture.Host.App.Services.GetRequiredService<ISandboxAccess>().GetAsync(TestContext.Current.CancellationToken);
        var (unconfigured, unconfiguredBody) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { });
        var (restored, restoredBody) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "" });

        listed.Should().Be(HttpStatusCode.OK);
        providers.EnumerateArray().Select(provider => provider.GetProperty("key").GetString()).Should().Contain(["container", "remote"]);
        var remote = providers.EnumerateArray().Single(provider => provider.GetProperty("key").GetString() == "remote");
        remote.GetProperty("schema").GetProperty("properties").GetProperty("token").GetProperty("writeOnly").GetBoolean().Should().BeTrue();
        remote.GetProperty("languages").EnumerateArray().Select(language => language.GetString()).Should().Contain("script");
        providers.EnumerateArray().Single(provider => provider.GetProperty("key").GetString() == "container").GetProperty("capabilities").EnumerateArray().Select(capability => capability.GetString())
            .Should().Contain(["fileInput", "fileOutput"]);
        (before.GetProperty("source").GetString(), before.GetProperty("provider").GetString()).Should().Be(("configuration", PrismRag.Testing.Plugins.InMemoryPlugin.ProviderKey), "the deployment's selection stands until an administrator saves one");
        (unknown, unknownBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, SandboxErrorCodes.UnknownProvider));
        (invalid, invalidBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, SandboxErrorCodes.Invalid));
        invalidBody.GetProperty("errors").EnumerateObject().Select(field => field.Name).Should().BeEquivalentTo(["url", "timeoutSeconds", "colour"]);
        notObject.Should().Be(HttpStatusCode.BadRequest);
        saved.Should().Be(HttpStatusCode.OK);
        (savedBody.GetProperty("provider").GetString(), savedBody.GetProperty("source").GetString()).Should().Be(("remote", "settings"));
        savedBody.GetProperty("settings").GetProperty("token").GetString().Should().Be(SandboxConfiguration.SecretMask);
        savedBody.ToString().Should().NotContain(FakeExecutor.Token);
        tested.Should().Be(HttpStatusCode.OK);
        (test.GetProperty("succeeded").GetBoolean(), test.GetProperty("output").GetString()).Should().Be((true, "ok\n"));
        kept.GetProperty("settings").GetProperty("timeoutSeconds").GetInt32().Should().Be(25);
        testedAgain.GetProperty("succeeded").GetBoolean().Should().BeTrue("the masked token keeps the saved one");
        wrongToken.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        wrongToken.GetProperty("error").GetString().Should().Contain("401");
        unsavedMasked.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        selected.EnumerateArray().Single(provider => provider.GetProperty("key").GetString() == "remote").GetProperty("selected").GetBoolean().Should().BeTrue();
        ran.StandardOutput.Should().Be("ran remotely\n");
        settingsList.ToString().Should().NotContain(FakeExecutor.Token, "the token is in the secret store, named by reference");
        (cleared, clearedBody.GetProperty("source").GetString()).Should().Be((HttpStatusCode.OK, "none"));
        none.Should().BeNull();
        (unconfigured, unconfiguredBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, SandboxErrorCodes.NotConfigured));
        (restored, restoredBody.GetProperty("source").GetString()).Should().Be((HttpStatusCode.OK, "configuration"));
    }

    [Fact]
    public async Task A_new_secret_replaces_the_old__one_left_out_is_deleted__and_an_unselected_provider_is_tested_with_its_defaults()
    {
        using var admin = await fixture.SignedInAsync(SandboxHost.AdminEmail);
        var url = fixture.Executor.Address.ToString();
        var secrets = fixture.Host.App.Services.GetRequiredService<PrismRag.Abstractions.Security.ISecretStore>();
        var access = fixture.Host.App.Services.GetRequiredService<PrismRag.Infrastructure.Sandbox.SandboxAccess>();

        await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new { url, token = "first-token" } });
        var first = (await access.SelectionAsync(TestContext.Current.CancellationToken)).Settings["token"]!["$secret"]!.GetValue<string>();
        await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new { url, token = FakeExecutor.Token, timeoutSeconds = (int?)null } });
        var second = (await access.SelectionAsync(TestContext.Current.CancellationToken)).Settings["token"]!["$secret"]!.GetValue<string>();
        var (_, test) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { language = "script" });
        await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote", settings = new { url } });
        var (_, without) = await SandboxHost.SendAsync(admin, HttpMethod.Get, "api/v1/admin/sandbox");
        var (refused, nothingSaved) = await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote" });
        var (_, unselected) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { provider = "container", language = "cobol" });
        var (unselectedDefaults, defaults) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { provider = "remote", language = "script", settings = new { url, token = SandboxConfiguration.SecretMask } });
        var (badSettings, _) = await SandboxHost.SendAsync(admin, HttpMethod.Post, "api/v1/admin/sandbox:test", new { provider = "remote", settings = "not an object" });
        await SandboxHost.SendAsync(admin, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "" });

        second.Should().NotBe(first);
        await FluentActions.Awaiting(() => secrets.RevealAsync(new PrismRag.Abstractions.Security.SecretRef(first), TestContext.Current.CancellationToken)).Should().ThrowAsync<Exception>("the replaced secret is deleted");
        test.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        without.GetProperty("settings").TryGetProperty("token", out _).Should().BeFalse();
        await FluentActions.Awaiting(() => secrets.RevealAsync(new PrismRag.Abstractions.Security.SecretRef(second), TestContext.Current.CancellationToken)).Should().ThrowAsync<Exception>("a secret left out is deleted");
        (refused, nothingSaved.GetProperty("errors").EnumerateObject().Single().Name).Should().Be((HttpStatusCode.BadRequest, "url"), "the remote sandbox needs its address");
        unselected.GetProperty("succeeded").GetBoolean().Should().BeFalse("the container sandbox does not run cobol");
        unselected.GetProperty("error").GetString().Should().Contain("cobol");
        unselectedDefaults.Should().Be(HttpStatusCode.OK);
        defaults.GetProperty("succeeded").GetBoolean().Should().BeFalse("a masked token of a provider with no saved token is none");
        badSettings.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_a_platform_administrator__reaches_the_sandbox_configuration()
    {
        using var user = await fixture.UserAsync();

        var (providers, _) = await SandboxHost.SendAsync(user, HttpMethod.Get, "api/v1/admin/sandbox/providers");
        var (configuration, _) = await SandboxHost.SendAsync(user, HttpMethod.Get, "api/v1/admin/sandbox");
        var (saved, _) = await SandboxHost.SendAsync(user, HttpMethod.Put, "api/v1/admin/sandbox", new { provider = "remote" });
        var (tested, _) = await SandboxHost.SendAsync(user, HttpMethod.Post, "api/v1/admin/sandbox:test", new { });

        (providers, configuration, saved, tested).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }
}
