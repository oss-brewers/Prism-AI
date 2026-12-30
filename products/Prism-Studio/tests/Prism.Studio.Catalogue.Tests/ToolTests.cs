using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.Catalogue.Reading;
using Prism.Studio.Catalogue.Tools;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Tools;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Tests;

/// <summary>A service the tools of these tests call: it records each request and answers by path.</summary>
public sealed class ToolServiceStub : IAsyncLifetime
{
    private WebApplication? _app;

    public Uri Address { get; private set; } = null!;

    public ConcurrentQueue<(string Method, string PathAndQuery, Dictionary<string, string> Headers, string Body)> Requests { get; } = new();

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.Use(async (HttpContext http, RequestDelegate next) =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync();
            Requests.Enqueue((http.Request.Method, http.Request.Path + http.Request.QueryString, http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body));
            await next(http);
        });
        _app.MapGet("/orders/{id}", (string id) => Results.Json(new { id, status = "shipped" }));
        _app.MapPost("/orders", () => Results.Json(new { id = "A-2", status = "new" }, statusCode: 201));
        _app.MapGet("/nodes", () => Results.Json(new { name = "root" }));
        _app.MapGet("/secured", (HttpContext http) => Results.Text($"refused {http.Request.Headers.Authorization} {new string('x', 5000)}", statusCode: 401));
        _app.MapGet("/fine", (HttpContext http) => Results.Text($"fine for {http.Request.Headers.Authorization}"));
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

/// <summary>The tools' services on a migrated database, with the built-in and http sources of the runtime, as a member of acme.</summary>
internal sealed class ToolRig : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    private ToolRig(string owner, NpgsqlDataSource data, IToolSource[] extra)
    {
        Owner = owner;
        Data = data;
        Source = new StudioDataSource(data);
        var outbound = new OutboundHttpOptions();
        outbound.AllowedHosts.Add("127.0.0.1");
        var clients = new GuardedHttpClientFactory(outbound);
        Secrets = new ProtectedSecretStore(Source, new EphemeralDataProtectionProvider(), TimeProvider.System);
        _services = new ServiceCollection().AddSingleton(clients).AddSingleton(Secrets).BuildServiceProvider();
        Store = new ToolStore(Source, [new BuiltinToolSource(), new HttpToolSource(clients), .. extra], TimeProvider.System);
        Policies = new PostgreSqlPolicyStore(Source, new DeploymentPolicy(), []);
        Tools = new ToolService(Source, Store, Context, Policies, Audit, TimeProvider.System, _services);
        Credentials = new ToolCredentialService(Source, [Secrets], Tools, Context, Audit, TimeProvider.System);
        Reader = new CatalogueReader(Source, Context, Store);
    }

    public string Owner { get; }

    public NpgsqlDataSource Data { get; }

    public StudioDataSource Source { get; }

    public IWorkspaceContext Context { get; } = new WorkspaceContext();

    public CatalogueRig.Recorder Audit { get; } = new();

    public ProtectedSecretStore Secrets { get; }

    public ToolStore Store { get; }

    public PostgreSqlPolicyStore Policies { get; }

    public ToolService Tools { get; }

    public ToolCredentialService Credentials { get; }

    public CatalogueReader Reader { get; }

    public static async Task<ToolRig> CreateAsync(PostgreSqlFixture postgres, params IToolSource[] extra)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync();
            await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", connection);
            await insert.ExecuteNonQueryAsync();
        }

        return new ToolRig(owner, NpgsqlDataSource.Create(app), extra);
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await Data.DisposeAsync();
    }

    /// <summary>A source of another kind, whose schema takes anything: for a hash over the kind.</summary>
    internal sealed class EchoSource : IToolSource
    {
        public string Kind => "echo";

        public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object"}""");

        public ValueTask<Microsoft.Extensions.AI.AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => ValueTask.FromResult(new ToolTestResult(true, "echo"));
    }
}

/// <summary>T8.2: registration. The hash changes with the source's kind, its settings and the descriptor, and with nothing else; settings outside the
/// source's schema and an argument the settings do not place are refused; built-in tools are seeded, switched off and never edited.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ToolRegistrationTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ToolBody Lookup(string url = "https://orders.example/orders/{id}", string? risk = null, string? name = null, string? sharing = null, string? credential = null) => new()
    {
        Slug = "orders-lookup",
        Name = name ?? "Orders lookup",
        Description = "Finds an order.",
        Request = new ToolRequestBody { Method = "GET", Url = url },
        InputSchema = JsonElement.Parse("""{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        Risk = risk,
        Sharing = sharing,
        Credential = credential,
        CredentialKind = "bearer",
    };

    [Fact]
    public async Task The_hash_changes_with_the_kind_the_settings_or_the_descriptor_and_with_nothing_else()
    {
        await using var rig = await ToolRig.CreateAsync(postgres, new ToolRig.EchoSource());
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        await rig.Credentials.PutAsync("orders-key", new ToolCredentialBody { Kind = "bearer", Value = "sk-orders-0123456789" }, Ct);

        var first = (await rig.Tools.CreateAsync(Lookup(), Ct)).Value;
        first.RegistrationHash.Should().HaveLength(64);
        first.Descriptor.Name.Should().Be("orders_lookup");
        first.Risk.Should().Be("ReadOnly", "a GET is read-only unless the registration says otherwise");

        var renamed = (await rig.Tools.UpdateAsync("orders-lookup", Lookup(name: "Find an order", sharing: "private", credential: "orders-key"), Ct)).Value;
        renamed.RegistrationHash.Should().Be(first.RegistrationHash, "the name, the sharing and the default credential are not the tool's behaviour");
        renamed.Name.Should().Be("Find an order");
        renamed.Credential.Should().Be("orders-key");
        renamed.CredentialKind.Should().Be("bearer");

        var riskier = (await rig.Tools.UpdateAsync("orders-lookup", Lookup(risk: "StateChanging"), Ct)).Value;
        riskier.RegistrationHash.Should().NotBe(first.RegistrationHash, "the descriptor changed");
        var moved = (await rig.Tools.UpdateAsync("orders-lookup", Lookup(url: "https://orders2.example/orders/{id}"), Ct)).Value;
        moved.RegistrationHash.Should().NotBe(first.RegistrationHash, "the settings changed").And.NotBe(riskier.RegistrationHash);
        var back = (await rig.Tools.UpdateAsync("orders-lookup", Lookup(), Ct)).Value;
        back.RegistrationHash.Should().Be(first.RegistrationHash, "the same three parts give the same hash");

        var settings = first.Settings;
        ToolStore.HashOf("echo", settings, first.Descriptor).Should().NotBe(ToolStore.HashOf("http", settings, first.Descriptor), "the kind is one of the three");
        var echo = (await rig.Tools.CreateAsync(new ToolBody { Slug = "echo", Source = "echo", Settings = settings, InputSchema = first.InputSchema, Risk = "ReadOnly", ModelName = "orders_lookup", Description = "Finds an order.", CredentialKind = "bearer" }, Ct)).Value;
        echo.RegistrationHash.Should().Be(ToolStore.HashOf("echo", settings, first.Descriptor));
        rig.Audit.Entries.Where(e => e.Action == "studio.catalogue.changed" && e.TargetKind == "tool").Should().HaveCountGreaterThanOrEqualTo(6);
    }

    [Fact]
    public async Task Settings_outside_the_schema_and_an_argument_the_settings_do_not_place_are_refused()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);

        var badMethod = await rig.Tools.CreateAsync(new ToolBody { Slug = "x", Request = new ToolRequestBody { Method = "FETCH", Url = "https://a.example/" } }, Ct);
        badMethod.Error!.Fields.Should().ContainSingle(f => f.Field == "settings.method" && f.Code == "schema");

        var unplaced = await rig.Tools.CreateAsync(Lookup(url: "https://orders.example/orders"), Ct);
        unplaced.Error!.Fields.Should().ContainSingle(f => f.Field == "settings").Which.Message.Should().Contain("'id'");

        var unknown = await rig.Tools.CreateAsync(new ToolBody { Slug = "y", Source = "smoke-signals" }, Ct);
        unknown.Error!.Fields.Single().Field.Should().Be("source");
        (await rig.Tools.CreateAsync(Lookup() with { Credential = "nowhere" }, Ct)).Error!.Fields.Single().Field.Should().Be("credential");
        (await rig.Tools.CreateAsync(Lookup() with { Risk = "Harmless" }, Ct)).Error!.Fields.Single().Field.Should().Be("risk");
        (await rig.Tools.CreateAsync(Lookup() with { Slug = "Bad Slug" }, Ct)).Error!.Fields.Single().Field.Should().Be("slug");

        (await rig.Tools.CreateAsync(Lookup(), Ct)).IsSuccess.Should().BeTrue();
        (await rig.Tools.CreateAsync(Lookup(), Ct)).Error!.Fields.Single().Code.Should().Be("taken");
    }

    [Fact]
    public async Task Built_in_tools_are_seeded_for_the_workspace_switched_off_and_never_edited_and_only_an_administrator_changes_tools()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using (CatalogueRig.As(WorkspaceRole.Builder))
        {
            var listed = (await rig.Tools.ListAsync(Ct)).Value.Items;
            listed.Where(t => t.Builtin).Select(t => t.Slug).Should().Equal("file-list", "file-read", "file-write", "http-fetch");
            listed.Should().OnlyContain(t => t.Enabled && t.Allowed);
            (await rig.Tools.CreateAsync(Lookup(), Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
            (await rig.Tools.EnableAsync("file-write", false, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }

        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        (await rig.Tools.UpdateAsync("file-read", Lookup(), Ct)).Error!.Fields.Single().Field.Should().Be("source");
        (await rig.Tools.DeleteAsync("file-read", Ct)).Error!.Fields.Single().Field.Should().Be("slug");
        var off = (await rig.Tools.EnableAsync("file-write", false, Ct)).Value;
        off.Enabled.Should().BeFalse();
        (await rig.Reader.FindToolAsync("file-write", Ct)).State.Should().Be(LookupState.NotPermitted, "a tool switched off is not used");
        (await rig.Reader.FindToolAsync("file-read", Ct)).Value!.Source.Kind.Should().Be("builtin");
    }

    [Fact]
    public async Task The_reader_answers_the_plan_a_publication_pins_and_lists_what_validation_needs()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        await rig.Policies.SaveAsync(CatalogueRig.Acme, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = "ReadOnly" } }, null, "user:ada", DateTimeOffset.UtcNow, Ct);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        await rig.Credentials.PutAsync("orders-key", new ToolCredentialBody { Kind = "bearer", Value = "sk-orders-0123456789" }, Ct);
        var tool = (await rig.Tools.CreateAsync(Lookup(credential: "orders-key"), Ct)).Value;
        var risky = (await rig.Tools.CreateAsync(Lookup(risk: "Destructive") with { Slug = "orders-cancel", Request = new ToolRequestBody { Method = "POST", Url = "https://orders.example/orders/{id}/cancel" } }, Ct)).Value;
        (await rig.Tools.CreateAsync(Lookup(sharing: "private") with { Slug = "mine" }, Ct)).IsSuccess.Should().BeTrue();

        var found = await rig.Reader.FindToolAsync("orders-lookup", Ct);
        found.Value!.Hash.Should().Be(tool.RegistrationHash);
        found.Value.Credential.Should().Be("orders-key");
        found.Value.Descriptor.Risk.Should().Be("ReadOnly");
        (await rig.Reader.FindToolAsync("nothing", Ct)).State.Should().Be(LookupState.Missing);
        risky.Allowed.Should().BeFalse("the policy's ceiling is read-only");
        risky.PolicyRules.Should().NotBeEmpty();

        var listing = await rig.Reader.ListAsync(Ct);
        listing.Kinds.Should().Equal("tool");
        listing.Secrets.Should().Contain("orders-key", "bearer");
        listing.Items.Single(i => i.Slug == "orders-lookup").Should().Match<CatalogueListingItem>(i => i.Usable && i.Risk == "ReadOnly" && i.Host == "orders.example"
            && i.CredentialKind == "bearer" && i.DefaultCredential == "orders-key" && i.Hash == tool.RegistrationHash && i.ModelNames.Single() == "orders_lookup");

        using (WorkspaceContext.Begin(new Principal(CatalogueRig.Acme, "user:someone-else", PrincipalKind.User), WorkspaceRole.Builder))
        {
            (await rig.Reader.FindToolAsync("mine", Ct)).State.Should().Be(LookupState.NotPermitted, "a private tool is its owner's");
            (await rig.Reader.ListAsync(Ct)).Items.Single(i => i.Slug == "mine").Usable.Should().BeFalse();
        }
    }
}

/// <summary>T8.2: an OpenAPI description's operations become tools whose calls reach the service as the description says; a <c>$ref</c> cycle and an
/// operation without an identifier are handled.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class OpenApiImportTests(PostgreSqlFixture postgres, ToolServiceStub stub) : IClassFixture<ToolServiceStub>
{
    private readonly ToolServiceStub _stub = stub;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Description(Uri server) => $$"""
        {
          "openapi": "3.0.3",
          "info": { "title": "Orders", "version": "1" },
          "servers": [ { "url": "{{server.ToString().TrimEnd('/')}}" } ],
          "paths": {
            "/orders/{id}": {
              "parameters": [ { "name": "id", "in": "path", "required": true, "schema": { "type": "string" } } ],
              "get": {
                "operationId": "getOrder", "summary": "Get an order",
                "parameters": [
                  { "name": "verbose", "in": "query", "schema": { "type": "boolean" } },
                  { "$ref": "#/components/parameters/Trace" }
                ]
              }
            },
            "/orders": {
              "post": {
                "operationId": "createOrder", "summary": "Create an order",
                "requestBody": { "required": true, "content": { "application/json": { "schema": { "$ref": "#/components/schemas/NewOrder" } } } }
              }
            },
            "/nodes": {
              "get": {
                "summary": "The tree",
                "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Node" } } } } },
                "parameters": [ { "name": "filter", "in": "query", "schema": { "$ref": "#/components/schemas/Node" } } ]
              },
              "delete": { "summary": "Prune" }
            }
          },
          "components": {
            "parameters": { "Trace": { "name": "X-Trace", "in": "header", "schema": { "type": "string" } } },
            "schemas": {
              "NewOrder": { "type": "object", "required": ["item"], "properties": { "item": { "type": "string" }, "quantity": { "type": "integer" } } },
              "Node": { "type": "object", "properties": { "name": { "type": "string" }, "children": { "type": "array", "items": { "$ref": "#/components/schemas/Node" } } } }
            }
          }
        }
        """;

    [Fact]
    public async Task Operations_with_path_query_header_and_body_parameters_become_tools_whose_calls_reach_the_service_as_described()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);

        var read = (await rig.Tools.ReadOpenApiAsync(new OpenApiBody { Document = Description(_stub.Address) }, Ct)).Value;
        read.Title.Should().Be("Orders");
        read.Document.Should().HaveLength(64);
        read.Items.Select(o => (o.Id, o.Method, o.Risk)).Should().Equal(("getOrder", "GET", "ReadOnly"), ("createOrder", "POST", "StateChanging"), ("get-nodes", "GET", "ReadOnly"),
            ("delete-nodes", "DELETE", "Destructive"));

        var get = (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder", Slug = "get-order" }, Ct)).Value;
        get.Source.Should().Be("http", "an imported operation is stored as an http source's settings");
        get.Origin.Should().Be(new ToolOriginView("openapi", read.Document, "getOrder") { Server = _stub.Address.ToString().TrimEnd('/') },
            "the origin names the server the tool was registered with: the description's first when none is given");
        get.Description.Should().Be("Get an order");
        get.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("id");
        var post = (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = read.Document, Operation = "createOrder", Slug = "create-order" }, Ct)).Value;
        post.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("item");

        var got = (await rig.Tools.TestAsync("get-order", new ToolTestBody { Arguments = JsonElement.Parse("""{"id":"A 1","verbose":true,"X_Trace":"t-1"}""") }, Ct)).Value;
        got.Outcome.Should().Be("succeeded", got.Result);
        got.Status.Should().Be(200);
        var created = (await rig.Tools.TestAsync("create-order", new ToolTestBody { Arguments = JsonElement.Parse("""{"item":"book","quantity":2}""") }, Ct)).Value;
        created.Outcome.Should().Be("succeeded", created.Result);

        var requests = _stub.Requests.ToArray();
        requests.Should().Contain(r => r.Method == "GET" && r.PathAndQuery == "/orders/A%201?verbose=true" && r.Headers["X-Trace"] == "t-1");
        var body = requests.Single(r => r.Method == "POST" && r.PathAndQuery == "/orders").Body;
        JsonElement.Parse(body).Should().Match<JsonElement>(b => b.GetProperty("item").GetString() == "book" && b.GetProperty("quantity").GetInt32() == 2);
    }

    [Fact]
    public async Task An_imported_tool_says_which_server_it_was_registered_with_and_an_update_that_names_none_keeps_it()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        const string Second = "https://eu.orders.example/v2";
        var description = Description(_stub.Address).Replace("\"servers\": [ ", $"\"servers\": [ {{ \"url\": \"https://us.orders.example\" }}, {{ \"url\": \"{Second}\" }}, ", StringComparison.Ordinal);
        var read = (await rig.Tools.ReadOpenApiAsync(new OpenApiBody { Document = description }, Ct)).Value;
        read.Servers.Should().StartWith(["https://us.orders.example", Second]);

        // Registered with the description's second server: the origin says so, and the address is that server's.
        var made = (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder", Slug = "get-order", Server = Second }, Ct)).Value;
        made.Origin!.Server.Should().Be(Second);
        made.Request!.Url.Should().Be(Second + "/orders/{id}");

        // An update that names no server keeps it, rather than taking the description's first; one that names another moves the tool.
        var edited = (await rig.Tools.UpdateAsync("get-order", new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder", Description = "Reads an order." }, Ct)).Value;
        edited.Description.Should().Be("Reads an order.");
        edited.Origin!.Server.Should().Be(Second);
        edited.Request!.Url.Should().Be(Second + "/orders/{id}");
        edited.RegistrationHash.Should().NotBe(made.RegistrationHash, "the description changed");
        var moved = (await rig.Tools.UpdateAsync("get-order", new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder", Server = "https://us.orders.example" }, Ct)).Value;
        moved.Origin!.Server.Should().Be("https://us.orders.example");
        moved.Request!.Url.Should().Be("https://us.orders.example/orders/{id}");
        (await rig.Tools.UpdateAsync("get-order", new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder", Server = "not an address" }, Ct))
            .Error!.Fields.Single().Field.Should().Be("server");

        // A tool registered before the server was recorded keeps the server its address shows, and from then on its origin names it.
        await rig.Tools.UpdateAsync("get-order", new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder", Server = Second }, Ct);
        await rig.ExecuteAsync("UPDATE prism_studio.tools SET origin = origin - 'server' WHERE slug = 'get-order'");
        (await rig.Tools.GetAsync("get-order", Ct)).Value.Origin!.Server.Should().BeNull();
        var kept = (await rig.Tools.UpdateAsync("get-order", new ToolBody { Source = "openapi", Document = read.Document, Operation = "getOrder" }, Ct)).Value;
        kept.Request!.Url.Should().Be(Second + "/orders/{id}");
        kept.Origin!.Server.Should().Be(Second);

        // Another operation's tool, made of the same description, takes the first server when none is named.
        var other = (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = read.Document, Operation = "createOrder", Slug = "create-order" }, Ct)).Value;
        other.Origin!.Server.Should().Be("https://us.orders.example");
    }

    [Fact]
    public async Task A_ref_cycle_and_an_operation_without_an_identifier_are_handled_and_a_description_that_is_not_one_is_refused()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var read = (await rig.Tools.ReadOpenApiAsync(new OpenApiBody { Document = Description(_stub.Address) }, Ct)).Value;

        var nodes = (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = read.Document, Operation = "get-nodes" }, Ct));
        nodes.IsSuccess.Should().BeTrue(nodes.Error?.Message);
        nodes.Value.Slug.Should().Be("get-nodes", "the slug is made from the name, which is the operation's when none is given");
        var filter = nodes.Value.InputSchema.GetProperty("properties").GetProperty("filter");
        filter.GetProperty("properties").GetProperty("children").GetProperty("items").GetProperty("description").GetString().Should().Contain("recursive");
        (await rig.Tools.TestAsync("get-nodes", null, Ct)).Value.Outcome.Should().Be("succeeded");

        (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = read.Document, Operation = "nothing", Slug = "n" }, Ct)).Error!.Fields.Single().Field.Should().Be("operation");
        (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = new string('0', 64), Operation = "getOrder", Slug = "n" }, Ct)).Error!.Fields.Single().Field.Should().Be("document");
        (await rig.Tools.ReadOpenApiAsync(new OpenApiBody { Document = "openapi: 3.0.0" }, Ct)).Error!.Message.Should().Contain("JSON");
        (await rig.Tools.ReadOpenApiAsync(new OpenApiBody { Document = """{"swagger":"2.0","paths":{}}""" }, Ct)).Error!.Message.Should().Contain("OpenAPI 3");
        var noServer = Description(_stub.Address).Replace("\"servers\"", "\"elsewhere\"", StringComparison.Ordinal);
        var bare = (await rig.Tools.ReadOpenApiAsync(new OpenApiBody { Document = noServer }, Ct)).Value;
        (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = bare.Document, Operation = "getOrder", Slug = "n" }, Ct)).Error!.Fields.Single().Field.Should().Be("server");
        (await rig.Tools.CreateAsync(new ToolBody { Source = "openapi", Document = bare.Document, Operation = "getOrder", Slug = "n", Server = _stub.Address.ToString() }, Ct)).IsSuccess.Should().BeTrue();
    }
}

/// <summary>T8.2: a test answers the outcome and the status, never a secret and at most 2,000 characters of a body; so does a credential's test, through
/// a tool that reads it. The moved credential tests, adapted: a value is written to the secret store and never read back; a credential a tool reads is
/// not deleted.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class ToolTestRouteTests(PostgreSqlFixture postgres, ToolServiceStub stub) : IClassFixture<ToolServiceStub>
{
    private const string Secret = "sk-very-secret-0123456789";

    private readonly ToolServiceStub _stub = stub;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_answer_holds_no_secret_and_at_most_two_thousand_characters_of_a_body()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var set = (await rig.Credentials.PutAsync("svc-key", new ToolCredentialBody { Kind = "bearer", Value = Secret, PublicFields = new Dictionary<string, string> { ["account"] = "acme" } }, Ct)).Value;
        set.PublicFields.Should().Contain("account", "acme");
        JsonSerializer.Serialize(set).Should().NotContain(Secret);
        (await rig.Secrets.ReadAsync(CatalogueRig.Acme, "svc-key", Ct)).Should().Be(Secret, "the value is in the secret store");

        await rig.Tools.CreateAsync(new ToolBody { Slug = "secured", Request = new ToolRequestBody { Method = "GET", Url = new Uri(_stub.Address, "secured").ToString() }, Credential = "svc-key" }, Ct);
        await rig.Tools.CreateAsync(new ToolBody { Slug = "fine", Request = new ToolRequestBody { Method = "GET", Url = new Uri(_stub.Address, "fine").ToString() }, Credential = "svc-key" }, Ct);

        var refused = (await rig.Tools.TestAsync("secured", null, Ct)).Value;
        refused.Outcome.Should().Be("failed");
        refused.Status.Should().Be(401);
        refused.Result.Should().NotContain(Secret).And.Contain("[secret]");
        refused.Result.Length.Should().BeLessThanOrEqualTo(2000);
        _stub.Requests.Should().Contain(r => r.PathAndQuery == "/secured" && r.Headers["Authorization"] == $"Bearer {Secret}", "the credential is placed as the tool says");

        var fine = (await rig.Credentials.TestAsync("svc-key", new ToolCredentialTestBody { Tool = "fine" }, Ct)).Value;
        fine.Outcome.Should().Be("succeeded");
        fine.Status.Should().Be(200);
        fine.Result.Should().NotContain(Secret);
        (await rig.Credentials.TestAsync("svc-key", null, Ct)).Value.Status.Should().Be(200, "without a tool named, the first that reads it: fine");
        (await rig.Credentials.TestAsync("nothing", null, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        JsonSerializer.Serialize(rig.Audit.Entries).Should().NotContain(Secret);
    }

    [Fact]
    public async Task Credentials_are_listed_without_values_changed_by_an_administrator_and_not_deleted_while_a_tool_reads_them()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using (CatalogueRig.As(WorkspaceRole.Builder))
        {
            (await rig.Credentials.PutAsync("k", new ToolCredentialBody { Kind = "bearer", Value = Secret }, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }

        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        (await rig.Credentials.PutAsync("Bad", new ToolCredentialBody { Kind = "bearer", Value = Secret }, Ct)).Error!.Fields.Single().Field.Should().Be("name");
        (await rig.Credentials.PutAsync("k", new ToolCredentialBody { Kind = "smoke", Value = Secret }, Ct)).Error!.Fields.Single().Field.Should().Be("kind");
        (await rig.Credentials.PutAsync("k", new ToolCredentialBody { Kind = "bearer" }, Ct)).Error!.Fields.Single().Field.Should().Be("value");
        (await rig.Credentials.PutAsync("k", new ToolCredentialBody { Kind = "basic", Value = Secret, PublicFields = new Dictionary<string, string> { ["user"] = Secret } }, Ct))
            .Error!.Fields.Single().Field.Should().Be("publicFields");

        await rig.Credentials.PutAsync("k", new ToolCredentialBody { Kind = "bearer", Value = Secret }, Ct);
        var kept = (await rig.Credentials.PutAsync("k", new ToolCredentialBody { Kind = "header", PublicFields = new Dictionary<string, string> { ["header"] = "X-Key" } }, Ct)).Value;
        kept.Kind.Should().Be("header");
        (await rig.Secrets.ReadAsync(CatalogueRig.Acme, "k", Ct)).Should().Be(Secret, "a change without a value keeps the value");

        await rig.Tools.CreateAsync(new ToolBody { Slug = "uses-k", Request = new ToolRequestBody { Method = "GET", Url = "https://a.example/", CredentialPlacement = "header:X-Key" }, Credential = "k" }, Ct);
        var listed = (await rig.Credentials.ListAsync(Ct)).Value.Items.Single();
        listed.UsedBy.Should().Equal("uses-k");
        var refused = await rig.Credentials.DeleteAsync("k", Ct);
        refused.Error!.Code.Should().Be(StudioErrors.CatalogueInUse);
        refused.Error.Details!["tools"].Should().Be("uses-k");

        await rig.Tools.DeleteAsync("uses-k", Ct);
        (await rig.Credentials.DeleteAsync("k", Ct)).IsSuccess.Should().BeTrue();
        (await rig.Secrets.ReadAsync(CatalogueRig.Acme, "k", Ct)).Should().BeNull("the value goes with the credential");
        (await rig.Credentials.ListAsync(Ct)).Value.Items.Should().BeEmpty();
    }
}

/// <summary>T8.2: a tool that a live version pins is not deleted (<c>studio.catalogue.in_use</c>, with the versions); one that only an older version
/// pins is.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class InUseTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deleting_a_tool_that_a_live_version_pins_is_refused_with_the_versions()
    {
        await using var rig = await ToolRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var tool = (await rig.Tools.CreateAsync(new ToolBody { Slug = "orders", Request = new ToolRequestBody { Method = "GET", Url = "https://orders.example/" } }, Ct)).Value;
        var solution = Guid.CreateVersion7();
        var design = Guid.CreateVersion7();
        var person = Guid.CreateVersion7();
        await rig.ExecuteAsync($$$"""
            INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by) VALUES ('{{{solution}}}', 'acme', 'support', 'Support', '{{{person}}}', now(), now(), '{{{person}}}');
            INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, latest_version, live_version, owner_user_id, created_at, updated_at, updated_by)
                VALUES ('{{{design}}}', 'acme', '{{{solution}}}', 'agent', 'helper', 'Helper', 2, 1, '{{{person}}}', now(), now(), '{{{person}}}');
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
                VALUES (gen_random_uuid(), 'acme', '{{{design}}}', 1, '{}', 'h1', '{"tools":{"orders":"{{{tool.RegistrationHash}}}"}}', '[]', 0, 'test', '{{{person}}}', now()),
                       (gen_random_uuid(), 'acme', '{{{design}}}', 2, '{}', 'h2', '{"tools":{}}', '[]', 0, 'test', '{{{person}}}', now());
            """);

        var refused = await rig.Tools.DeleteAsync("orders", Ct);

        refused.Error!.Code.Should().Be(StudioErrors.CatalogueInUse);
        refused.Error.Details!["versions"].Should().Be("support/helper@1");
        refused.Error.Message.Should().Contain("support/helper@1");

        await rig.ExecuteAsync($"UPDATE prism_studio.designs SET live_version = 2 WHERE id = '{design}'");
        (await rig.Tools.DeleteAsync("orders", Ct)).IsSuccess.Should().BeTrue("only an older version pins it now");
        (await rig.Tools.GetAsync("orders", Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }
}
