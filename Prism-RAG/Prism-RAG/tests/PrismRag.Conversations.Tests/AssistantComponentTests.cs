using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Conversations.Tests;

[CollectionDefinition(Name)]
public sealed class ConversationsDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Conversations database";
}

/// <summary>
/// The API host on a test server with a team workspace whose owner has two instances of the scripted provider, its chat
/// and embedding models as the workspace's defaults, and members of every role.
/// </summary>
public class ConversationsHost(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "assistants-owner@example.com";

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    /// <summary>The embedding model of the second instance: the same model to the provider, another to a dataset.</summary>
    public static string OtherEmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@other@{ScriptedModelProvider.ProviderId}";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public string Team { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, Options, TestContext.Current.CancellationToken);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await SignedInAsync(Email);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Assistants team" }, cancellationToken: TestContext.Current.CancellationToken))!.Id!;
        owner.Workspace = Team;
        foreach (var instance in new[] { "main", "other" })
        {
            (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = instance, apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        }

        await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/chat", new { model = ChatModel });
        await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model = EmbeddingModel });
    }

    /// <summary>How the host is started; the defaults here, and scripted services in a derived fixture.</summary>
    protected virtual ApiTestHostOptions? Options => null;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> SignedInAsync(string email, string? workspace = null)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace;
        return client;
    }

    public Task<PrismRagClient> OwnerAsync() => SignedInAsync(Email, Team);

    /// <summary>A user who joins the team workspace in the role given.</summary>
    public async Task<PrismRagClient> MemberAsync(string role)
    {
        var email = $"member-{IdFactory.System.NewGuid():N}@example.com";
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Register.PostAsync(new Generated.RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = "Member" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await OwnerAsync();
        var invitation = await owner.V1.Workspaces[Team].Invitations.PostAsync(new Generated.InviteMemberRequest { Email = email, Role = role }, cancellationToken: TestContext.Current.CancellationToken);
        var token = Uri.UnescapeDataString(invitation!.Link!.Split("token=")[1]);
        var member = await SignedInAsync(email);
        await member.V1.Invitations[token].Accept.PostAsync(cancellationToken: TestContext.Current.CancellationToken);
        member.Workspace = Team;
        return member;
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), response.Headers.ETag?.Tag);
    }

    /// <summary>Creates a dataset as the client, of the embedding model given, shared with the workspace or private.</summary>
    public static async Task<string> DatasetAsync(PrismRagClient client, string? embeddingModel = null, string sharing = "workspace")
    {
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name = $"Dataset {IdFactory.System.NewGuid():N}", embeddingModel = embeddingModel ?? EmbeddingModel, sharingScope = sharing });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }
}

/// <summary>Creating, changing, copying and deleting assistants through the API (FR-CHAT-001…005, 020; FR-ID-023).</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class AssistantCommandsTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    [Fact]
    public async Task An_assistant_created_with_a_name_alone__takes_the_workspaces_chat_model__the_default_prompt__and_round_trips()
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await ConversationsHost.DatasetAsync(owner);

        var (status, created, etag) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", datasets = new[] { dataset }, greeting = "Hello", variables = new[] { new { key = "role", optional = false } } });
        var (_, read, readTag) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{created.GetProperty("id").GetString()}");

        status.Should().Be(HttpStatusCode.Created, created.ToString());
        etag.Should().NotBeNullOrEmpty();
        readTag.Should().Be(etag);
        created.GetProperty("chatModel").GetString().Should().Be(ConversationsHost.ChatModel);
        created.GetProperty("systemPrompt").GetString().Should().Contain("{knowledge}");
        created.GetProperty("generation").GetProperty("preset").GetString().Should().Be("precise");
        created.GetProperty("retrieval").GetProperty("topN").GetInt32().Should().Be(8);
        read.ToString().Should().Be(created.ToString(), "the settings round-trip");
        read.GetProperty("datasets")[0].GetString().Should().Be(dataset);
        read.GetProperty("variables")[0].GetProperty("key").GetString().Should().Be("role");
    }

    [Fact]
    public async Task A_dataset_the_creator_cannot_see__and_datasets_of_two_embedding_models__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var hidden = await ConversationsHost.DatasetAsync(owner, sharing: "private");
        var main = await ConversationsHost.DatasetAsync(editor);
        var other = await ConversationsHost.DatasetAsync(editor, ConversationsHost.OtherEmbeddingModel);

        var (unseen, unseenBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", datasets = new[] { hidden } });
        var (mixed, mixedBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", datasets = new[] { main, other } });

        unseen.Should().Be(HttpStatusCode.NotFound);
        unseenBody.GetProperty("code").GetString().Should().Be("dataset.not_found");
        mixed.Should().Be(HttpStatusCode.BadRequest);
        mixedBody.GetProperty("code").GetString().Should().Be("retrieval.embedding_models_differ");
        mixedBody.GetProperty("detail").GetString().Should().Contain(ConversationsHost.EmbeddingModel).And.Contain(ConversationsHost.OtherEmbeddingModel);
    }

    [Fact]
    public async Task A_model_that_cannot_chat__a_malformed_model__and_settings_out_of_range__are_refused()
    {
        using var owner = await fixture.OwnerAsync();

        var (embedding, embeddingBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", chatModel = ConversationsHost.EmbeddingModel });
        var (malformed, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", chatModel = "no-model" });
        var (range, rangeBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", preset = "manual", temperature = 3, retrieval = new { topN = 0 } });

        embedding.Should().Be(HttpStatusCode.UnprocessableEntity, embeddingBody.ToString());
        malformed.Should().Be(HttpStatusCode.BadRequest);
        range.Should().Be(HttpStatusCode.BadRequest);
        rangeBody.GetProperty("errors").TryGetProperty("retrieval.topN", out _).Should().BeTrue(rangeBody.ToString());
    }

    [Fact]
    public async Task An_update_replaces_the_settings__a_stale_tag_is_412__and_the_chat_model_is_kept_when_none_is_named()
    {
        using var owner = await fixture.OwnerAsync();
        var (_, created, etag) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", greeting = "Hi" });
        var path = $"api/v1/assistants/{created.GetProperty("id").GetString()}";

        var (status, updated, newTag) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, path, new { name = "Renamed", preset = "creative" }, etag);
        var (stale, staleBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, path, new { name = "Again" }, etag);
        var (untagged, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, path, new { name = "Again" });

        status.Should().Be(HttpStatusCode.OK, updated.ToString());
        newTag.Should().NotBe(etag);
        updated.GetProperty("name").GetString().Should().Be("Renamed");
        updated.GetProperty("generation").GetProperty("temperature").GetDouble().Should().Be(0.8);
        updated.GetProperty("greeting").ValueKind.Should().Be(JsonValueKind.Null, "a replacement leaves out what it does not give");
        updated.GetProperty("chatModel").GetString().Should().Be(ConversationsHost.ChatModel);
        stale.Should().Be(HttpStatusCode.PreconditionFailed, staleBody.ToString());
        untagged.Should().Be(HttpStatusCode.PreconditionRequired);
    }

    [Fact]
    public async Task A_copy_has_every_setting_and_a_name_of_its_own__and_a_deleted_assistant_is_gone()
    {
        using var owner = await fixture.OwnerAsync();
        var (_, created, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper", greeting = "Hi", preset = "balanced" });
        var id = created.GetProperty("id").GetString();

        var (copied, copy, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{id}:duplicate", new { });
        var (named, namedCopy, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{id}:duplicate", new { name = "Second" });
        var (deleted, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/assistants/{id}");
        var (gone, goneBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{id}");

        copied.Should().Be(HttpStatusCode.Created, copy.ToString());
        copy.GetProperty("name").GetString().Should().Be("Helper (copy)");
        copy.GetProperty("id").GetString().Should().NotBe(id);
        copy.GetProperty("greeting").GetString().Should().Be("Hi");
        copy.GetProperty("generation").ToString().Should().Be(created.GetProperty("generation").ToString());
        named.Should().Be(HttpStatusCode.Created);
        namedCopy.GetProperty("name").GetString().Should().Be("Second");
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
        goneBody.GetProperty("code").GetString().Should().EndWith("not_found");
    }

    [Fact]
    public async Task Another_member__cannot_read__change__copy_or_delete_the_creators_assistant()
    {
        using var editor = await fixture.MemberAsync("editor");
        using var owner = await fixture.OwnerAsync();
        var (_, created, etag) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Mine" });
        var path = $"api/v1/assistants/{created.GetProperty("id").GetString()}";

        var answers = new[]
        {
            (await ConversationsHost.SendAsync(owner, HttpMethod.Get, path)).Status,
            (await ConversationsHost.SendAsync(owner, HttpMethod.Put, path, new { name = "Theirs" }, etag)).Status,
            (await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"{path}:duplicate", new { })).Status,
            (await ConversationsHost.SendAsync(owner, HttpMethod.Delete, path)).Status,
        };

        answers.Should().OnlyContain(status => status == HttpStatusCode.NotFound, "an assistant is private to its creator, whatever the role of the one who asks");
        (await ConversationsHost.SendAsync(editor, HttpMethod.Get, path)).Status.Should().Be(HttpStatusCode.OK);
    }
}

/// <summary>The avatar of an assistant (FR-CHAT-001): a PNG, JPEG or WebP image of at most 4 MB, the creator's alone.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class AssistantAvatarTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    /// <summary>The smallest PNG: one transparent pixel.</summary>
    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    private static async Task<(HttpStatusCode Status, byte[] Body, string? Type, string? ETag)> PutAsync(PrismRagClient client, string path, byte[] image, string type = "image/png")
    {
        using var content = new ByteArrayContent(image);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        using var response = await client.Http.PutAsync(new Uri(path, UriKind.Relative), content, TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken), response.Content.Headers.ContentType?.MediaType, response.Headers.ETag?.Tag);
    }

    private static async Task<(HttpStatusCode Status, byte[] Body, string? Type)> GetAsync(PrismRagClient client, string path)
    {
        using var response = await client.Http.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken), response.Content.Headers.ContentType?.MediaType);
    }

    private static bool HasAvatar(byte[] body) => JsonDocument.Parse(body).RootElement.GetProperty("hasAvatar").GetBoolean();

    [Fact]
    public async Task An_image_is_stored__served_as_its_kind__replaced__copied_with_the_assistant__and_removed()
    {
        using var owner = await fixture.OwnerAsync();
        var (_, created, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Pictured" });
        var id = created.GetProperty("id").GetString();
        var path = $"api/v1/assistants/{id}/avatar";
        created.GetProperty("hasAvatar").GetBoolean().Should().BeFalse();
        (await GetAsync(owner, path)).Status.Should().Be(HttpStatusCode.NotFound);

        // The kind is read from the image, not from what the request says.
        var (set, setBody, _, _) = await PutAsync(owner, path, _png, "application/octet-stream");
        set.Should().Be(HttpStatusCode.OK, System.Text.Encoding.UTF8.GetString(setBody));
        HasAvatar(setBody).Should().BeTrue();
        var (served, image, type) = await GetAsync(owner, path);
        served.Should().Be(HttpStatusCode.OK);
        type.Should().Be("image/png");
        image.Should().Equal(_png);

        var (copied, copy, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{id}:duplicate", new { });
        copied.Should().Be(HttpStatusCode.Created);
        copy.GetProperty("hasAvatar").GetBoolean().Should().BeTrue();

        var (removed, removedBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Delete, path);
        removed.Should().Be(HttpStatusCode.OK);
        removedBody.GetProperty("hasAvatar").GetBoolean().Should().BeFalse();
        (await GetAsync(owner, path)).Status.Should().Be(HttpStatusCode.NotFound);

        var (copyServed, copyImage, _) = await GetAsync(owner, $"api/v1/assistants/{copy.GetProperty("id").GetString()}/avatar");
        copyServed.Should().Be(HttpStatusCode.OK, "the copy has an image of its own");
        copyImage.Should().Equal(_png);
    }

    [Fact]
    public async Task A_file_that_is_no_image__and_an_image_over_4_MB__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (_, created, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Plain" });
        var path = $"api/v1/assistants/{created.GetProperty("id").GetString()}/avatar";

        var (notImage, notImageBody, _, _) = await PutAsync(owner, path, "<svg onload=alert(1)>"u8.ToArray(), "image/png");
        var large = new byte[AssistantAvatars.MaximumBytes + 1];
        _png.CopyTo(large, 0);
        var (tooLarge, tooLargeBody, _, _) = await PutAsync(owner, path, large);

        notImage.Should().Be(HttpStatusCode.BadRequest);
        JsonDocument.Parse(notImageBody).RootElement.GetProperty("code").GetString().Should().Be(ConversationsErrors.AvatarInvalid);
        tooLarge.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        JsonDocument.Parse(tooLargeBody).RootElement.GetProperty("code").GetString().Should().Be(ConversationsErrors.AvatarInvalid);
        (await GetAsync(owner, path)).Status.Should().Be(HttpStatusCode.NotFound);

        // Removing an avatar that is not there changes nothing.
        var (removed, removedBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Delete, path);
        removed.Should().Be(HttpStatusCode.OK);
        removedBody.GetProperty("hasAvatar").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Another_member__cannot_set__read_or_remove_the_creators_avatar()
    {
        using var editor = await fixture.MemberAsync("editor");
        using var owner = await fixture.OwnerAsync();
        var (_, created, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Private" });
        var path = $"api/v1/assistants/{created.GetProperty("id").GetString()}/avatar";
        (await PutAsync(editor, path, _png)).Status.Should().Be(HttpStatusCode.OK);

        var answers = new[]
        {
            (await PutAsync(owner, path, _png)).Status,
            (await GetAsync(owner, path)).Status,
            (await ConversationsHost.SendAsync(owner, HttpMethod.Delete, path)).Status,
        };

        answers.Should().OnlyContain(status => status == HttpStatusCode.NotFound);
        (await GetAsync(editor, path)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 1, 2, 3, 4, (byte)'W', (byte)'E', (byte)'B', (byte)'P' }, "image/webp")]
    [InlineData(new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8' }, null)]
    [InlineData(new byte[] { (byte)'<', (byte)'s', (byte)'v', (byte)'g' }, null)]
    [InlineData(new byte[0], null)]
    public void The_kind_of_an_image__is_read_from_its_first_bytes(byte[] image, string? kind) =>
        AssistantAvatars.MediaTypeOf(image).Should().Be(kind);
}

/// <summary>The list of assistants: only the creator's own, searched and paged.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class ListAssistantsTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    [Fact]
    public async Task A_member_lists_only_their_own_assistants__searched_by_name__sorted__and_paged()
    {
        using var writer = await fixture.MemberAsync("editor");
        using var other = await fixture.MemberAsync("editor");
        foreach (var name in new[] { "Travel desk", "Leave helper", "Travel planner" })
        {
            (await ConversationsHost.SendAsync(writer, HttpMethod.Post, "api/v1/assistants", new { name })).Status.Should().Be(HttpStatusCode.Created);
        }

        (await ConversationsHost.SendAsync(other, HttpMethod.Post, "api/v1/assistants", new { name = "Travel secret" })).Status.Should().Be(HttpStatusCode.Created);

        var (_, all, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, "api/v1/assistants?sort=name&includeTotal=true");
        var (_, travel, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, "api/v1/assistants?search=TRAVEL&sort=name");
        var (_, first, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, "api/v1/assistants?limit=2");
        var next = first.GetProperty("nextCursor").GetString();
        var (_, second, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, $"api/v1/assistants?limit=2&cursor={Uri.EscapeDataString(next!)}");
        var (badSort, _, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, "api/v1/assistants?sort=chatModel");

        Names(all).Should().Equal("Leave helper", "Travel desk", "Travel planner");
        all.GetProperty("total").GetInt64().Should().Be(3);
        Names(travel).Should().Equal("Travel desk", "Travel planner");
        Names(first).Should().Equal("Travel planner", "Leave helper");
        Names(second).Should().Equal("Travel desk");
        badSort.Should().Be(HttpStatusCode.BadRequest);
    }

    private static IReadOnlyList<string?> Names(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString())];
}

/// <summary>
/// The handlers' own refusals, which the routes' permission filter answers first: an assistant that is gone or not the
/// caller's, a caller who is no user, a setting a replacement breaks; and an id that is no assistant id.
/// </summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class AssistantHandlerTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private async Task<T> InWorkspaceAsync<T>(UserId? user, Func<PrismRag.Infrastructure.Dispatching.IDispatcher, Task<T>> work)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, user is null ? null : PrismRag.SharedKernel.WorkspaceRole.Owner);
        return await work(scope.ServiceProvider.GetRequiredService<PrismRag.Infrastructure.Dispatching.IDispatcher>());
    }

    private async Task<UserId> OwnerIdAsync()
    {
        using var owner = await fixture.OwnerAsync();
        var (_, me, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/me");
        return UserId.Parse(me.GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task An_assistant_that_is_not_there__is_not_found_by_every_handler__and_a_caller_who_is_no_user_has_none()
    {
        var user = await OwnerIdAsync();
        var workspace = WorkspaceId.Parse(fixture.Team);
        var missing = AssistantId.New();
        var request = new AssistantRequest("Helper");

        var get = await InWorkspaceAsync(user, dispatcher => dispatcher.QueryAsync(new GetAssistantQuery(workspace, missing), Cancellation));
        var update = await InWorkspaceAsync(user, dispatcher => dispatcher.SendAsync(new UpdateAssistantCommand(workspace, missing, request, 0), Cancellation));
        var copy = await InWorkspaceAsync(user, dispatcher => dispatcher.SendAsync(new DuplicateAssistantCommand(workspace, missing, new DuplicateAssistantRequest()), Cancellation));
        var delete = await InWorkspaceAsync(user, dispatcher => dispatcher.SendAsync(new DeleteAssistantCommand(workspace, missing), Cancellation));
        var create = await InWorkspaceAsync(null, dispatcher => dispatcher.SendAsync(new CreateAssistantCommand(workspace, request), Cancellation));
        var list = await InWorkspaceAsync(null, dispatcher => dispatcher.QueryAsync(new ListAssistantsQuery(workspace, null, new PrismRag.Infrastructure.Api.PageRequest(10, null, [], new Dictionary<string, string>(), false)), Cancellation));
        var nobodys = await InWorkspaceAsync(null, dispatcher => dispatcher.QueryAsync(new GetAssistantQuery(workspace, missing), Cancellation));
        using var image = new MemoryStream([0x89, 0x50, 0x4E, 0x47]);
        var setAvatar = await InWorkspaceAsync(user, dispatcher => dispatcher.SendAsync(new SetAssistantAvatarCommand(workspace, missing, image), Cancellation));
        var removeAvatar = await InWorkspaceAsync(user, dispatcher => dispatcher.SendAsync(new RemoveAssistantAvatarCommand(workspace, missing), Cancellation));
        var getAvatar = await InWorkspaceAsync(user, dispatcher => dispatcher.QueryAsync(new GetAssistantAvatarQuery(workspace, missing), Cancellation));

        new[] { get.Error, update.Error, copy.Error, delete.Error, nobodys.Error, setAvatar.Error, removeAvatar.Error, getAvatar.Error }.Should().OnlyContain(error => error.Code == ConversationsErrors.AssistantNotFound);
        create.Error.Kind.Should().Be(ErrorKind.Forbidden);
        list.Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_replacement_that_breaks_a_setting__a_copy_with_a_blank_name__and_a_model_that_cannot_chat__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (_, created, etag) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper" });
        var path = $"api/v1/assistants/{created.GetProperty("id").GetString()}";

        var (blank, blankBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, path, new { name = " " }, etag);
        var (model, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, path, new { name = "Helper", chatModel = ConversationsHost.EmbeddingModel }, etag);
        var (copy, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"{path}:duplicate", new { name = " " });
        var (malformed, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/assistants/not-an-id");
        var (createBlank, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = " " });

        blank.Should().Be(HttpStatusCode.BadRequest);
        blankBody.GetProperty("errors").TryGetProperty("name", out _).Should().BeTrue();
        model.Should().Be(HttpStatusCode.UnprocessableEntity);
        copy.Should().Be(HttpStatusCode.BadRequest);
        malformed.Should().Be(HttpStatusCode.NotFound);
        createBlank.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_list_sorts_by_several_fields__either_way()
    {
        using var writer = await fixture.MemberAsync("editor");
        foreach (var name in new[] { "Beta", "Alpha" })
        {
            await ConversationsHost.SendAsync(writer, HttpMethod.Post, "api/v1/assistants", new { name });
        }

        var (_, byUpdate, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, "api/v1/assistants?sort=updatedAt,-name");
        var (_, byName, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, "api/v1/assistants?sort=-name,createdAt,-updatedAt");
        var (_, searched, _) = await ConversationsHost.SendAsync(writer, HttpMethod.Get, $"api/v1/assistants?search={Uri.EscapeDataString("100%_\\")}");

        byUpdate.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Equal("Beta", "Alpha");
        byName.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Equal("Beta", "Alpha");
        searched.GetProperty("items").GetArrayLength().Should().Be(0, "the wildcards of the search are its own characters");
    }
}
