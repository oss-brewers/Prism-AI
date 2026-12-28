using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using PrismRag.Client;
using PrismRag.Migration.Execution;
using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Tests;

/// <summary>
/// The API target's answers to what a deployment says besides success: a user or an instance that exists already, an
/// invitation already sent or sent without email, a provider the deployment lacks, a model it does not list, a problem
/// document, a file missing from the export. The deployment is a scripted transport.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ApiImportTargetTests : IDisposable
{
    private readonly ScriptedTransport _transport = new();
    private readonly PrismRagClient _client;
    private readonly ImportPlan _plan = ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions("run-time-key"));
    private readonly ImportLedger _ledger = ImportLedger.InMemory();
    private readonly StepContext _context;
    private readonly ApiImportTarget _target;

    public ApiImportTargetTests()
    {
        _client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.test/"), ApiKey = "test-key", Transport = _transport, MaxRetries = 0 });
        _context = new StepContext(_plan, _ledger, TestExports.ScriptedOptions("run-time-key"), _plan.Report);
        _target = new ApiImportTarget(_client);
        foreach (var key in new[] { "workspace:u-alice", "workspace:u-bob", "user:u-alice", "user:u-bob", "user:u-carol", "provider:u-alice:fixtureai", "dataset:kb-manuals", "dataset:kb-faq", "model:1", "model:2" })
        {
            _ledger.Record(key, new LedgerEntry("id-" + key.Replace(':', '-'), "f", "kind", DateTimeOffset.UnixEpoch));
        }
    }

    public void Dispose()
    {
        _client.Dispose();
        _transport.Dispose();
    }

    private T Step<T>(string key)
        where T : PlanStep => (T)_plan.Find(key)!;

    private Task<string> CreateAsync(string key) => _target.CreateAsync(_plan.Find(key)!, _context, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_user_whose_address_is_taken_is_matched__and_an_inactive_one_is_deactivated()
    {
        _transport.Answer(HttpMethod.Post, "/rag/v1/admin/users", HttpStatusCode.Conflict, """{"title":"Taken","code":"identity.email_taken"}""");
        _transport.Answer(HttpMethod.Get, "/rag/v1/admin/users", HttpStatusCode.OK, """{"items":[{"id":"usr_other","email":"someone@example.com"},{"id":"usr_alice","email":"ALICE@example.com"}],"nextCursor":null}""");

        (await CreateAsync("user:u-alice")).Should().Be("usr_alice");
        _transport.Requests.Should().Contain("GET /rag/v1/admin/users?search=alice%40example.com");
        _plan.Report.Findings.Should().Contain(finding => finding.Message.StartsWith("A user with this email address was already in Prism-RAG", StringComparison.Ordinal));

        _transport.Answer(HttpMethod.Post, "/rag/v1/admin/users", HttpStatusCode.Created, """{"id":"usr_carol"}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/admin/users/usr_carol/deactivate", HttpStatusCode.NoContent, string.Empty);
        (await CreateAsync("user:u-carol")).Should().Be("usr_carol");
        _transport.Bodies["POST /rag/v1/admin/users"].Should().Contain("\"isPlatformAdmin\":false").And.Contain("carol@example.com").And.MatchRegex("\"password\":\"[^\"]{44}\"");

        _transport.Answer(HttpMethod.Get, "/rag/v1/admin/users", HttpStatusCode.OK, """{"items":[]}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/admin/users", HttpStatusCode.Conflict, """{"detail":"It exists.","code":"identity.email_taken"}""");
        var unmatched = () => CreateAsync("user:u-bob");
        (await unmatched.Should().ThrowAsync<ImportTargetException>()).Which.Status.Should().Be(409);
    }

    [Fact]
    public async Task Invitations__sent__by_link__to_the_importer__and_already_there()
    {
        _transport.Answer(HttpMethod.Get, "/rag/v1/me", HttpStatusCode.OK, """{"email":"alice@example.com"}""");
        (await CreateAsync("member:ut-1")).Should().Be("owner", "the importer owns the workspace already");

        _transport.Answer(HttpMethod.Post, "/rag/v1/workspaces/id-workspace-u-alice/invitations", HttpStatusCode.Created, """{"id":"inv-1","link":"https://rag.example.test/invite/abc"}""");
        (await CreateAsync("member:ut-2")).Should().Be("inv-1");
        _transport.Bodies["POST /rag/v1/workspaces/id-workspace-u-alice/invitations"].Should().Be("""{"email":"bob@example.com","role":"editor"}""");
        _plan.Report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Action && finding.Message.EndsWith("privately: https://rag.example.test/invite/abc", StringComparison.Ordinal));

        _transport.Answer(HttpMethod.Post, "/rag/v1/workspaces/id-workspace-u-alice/invitations", HttpStatusCode.Created, """{"id":"inv-2"}""");
        (await CreateAsync("member:ut-4")).Should().Be("inv-2");
        _plan.Report.Findings.Should().Contain(finding => finding.Message == "carol@example.com was sent an invitation by email; they join as editor when they accept it.");

        _transport.Answer(HttpMethod.Post, "/rag/v1/workspaces/id-workspace-u-bob/invitations", HttpStatusCode.Conflict, """{"title":"Already a member"}""");
        (await CreateAsync("member:ut-3")).Should().Be("existing");

        (await _target.UpdateAsync(Step<MemberStep>("member:ut-2"), "inv-1", _context, TestContext.Current.CancellationToken)).Should().BeFalse("an invitation is answered by a person");
    }

    [Fact]
    public async Task A_provider_the_deployment_lacks_fails__an_instance_that_exists_is_used()
    {
        _transport.Answer(HttpMethod.Get, "/rag/v1/model-providers", HttpStatusCode.OK, """[{"id":"openai"}]""");
        var missing = () => CreateAsync("provider:u-alice:fixtureai");
        (await missing.Should().ThrowAsync<ImportTargetException>()).WithMessage("The deployment has no provider 'scripted'*map FixtureAI*");

        var target = new ApiImportTarget(_client);
        _transport.Answer(HttpMethod.Get, "/rag/v1/model-providers", HttpStatusCode.OK, """[{"id":"scripted"}]""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/provider-instances", HttpStatusCode.Conflict, """{"title":"Exists"}""");
        _transport.Answer(HttpMethod.Get, "/rag/v1/provider-instances", HttpStatusCode.OK, """[{"id":"pi-9","providerId":"scripted","name":"fixtureai"}]""");
        (await target.CreateAsync(_plan.Find("provider:u-alice:fixtureai")!, _context, TestContext.Current.CancellationToken)).Should().Be("pi-9");
        _transport.Bodies["POST /rag/v1/provider-instances"].Should().Contain("\"apiKey\":\"run-time-key\"");
        _transport.Headers["POST /rag/v1/provider-instances"].Should().Be("id-workspace-u-alice");

        _transport.Answer(HttpMethod.Patch, "/rag/v1/provider-instances/pi-9", HttpStatusCode.OK, "{}");
        (await target.UpdateAsync(Step<ProviderStep>("provider:u-alice:fixtureai"), "pi-9", _context, TestContext.Current.CancellationToken)).Should().BeTrue();
        _transport.Bodies["PATCH /rag/v1/provider-instances/pi-9"].Should().Be("""{"baseUrl":null,"apiKey":"run-time-key"}""");
    }

    [Fact]
    public async Task A_model_the_provider_does_not_list_is_added_by_hand()
    {
        _transport.Answer(HttpMethod.Get, "/rag/v1/provider-instances/id-provider-u-alice-fixtureai/models", HttpStatusCode.OK, """[{"name":"scripted-chat"}]""");
        (await CreateAsync("model:1")).Should().Be("scripted-chat");
        _transport.Requests.Should().NotContain(request => request.StartsWith("POST", StringComparison.Ordinal));

        _transport.Answer(HttpMethod.Get, "/rag/v1/provider-instances/id-provider-u-alice-fixtureai/models", HttpStatusCode.BadGateway, """{"title":"The provider did not answer.","code":"models.provider_unavailable"}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/provider-instances/id-provider-u-alice-fixtureai/models", HttpStatusCode.Created, "{}");
        (await CreateAsync("model:2")).Should().Be("scripted-embed");
        _transport.Bodies["POST /rag/v1/provider-instances/id-provider-u-alice-fixtureai/models"].Should().Be("""{"name":"scripted-embed","capabilities":["embedding"],"contextWindow":512}""");
        _plan.Report.Findings.Should().Contain(finding => finding.Message.Contains("could not be listed (GET /rag/v1/provider-instances/id-provider-u-alice-fixtureai/models answered 502: The provider did not answer. (models.provider_unavailable))", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Updates_go_to_the_resources_an_earlier_run_made()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _transport.Answer(HttpMethod.Delete, "/rag/v1/admin/users/usr_1/platform-admin", HttpStatusCode.NoContent, string.Empty);
        _transport.Answer(HttpMethod.Post, "/rag/v1/admin/users/usr_1/deactivate", HttpStatusCode.NoContent, string.Empty);
        _transport.Answer(HttpMethod.Patch, "/rag/v1/workspaces/ws_1", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/default-models/chat", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Patch, "/rag/v1/datasets/ds_1", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/templates/ingestion/import-kbmanuals/draft", HttpStatusCode.OK, """{"draftHash":"h1"}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/templates/ingestion/import-kbmanuals:publish", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/datasets/ds_1/templates", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/assistants/as_1", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/agents/ag_1/draft", HttpStatusCode.OK, "{}");

        (await _target.UpdateAsync(Step<UserStep>("user:u-carol"), "usr_1", _context, cancellationToken)).Should().BeTrue();
        (await _target.UpdateAsync(Step<WorkspaceStep>("workspace:u-bob"), "ws_1", _context, cancellationToken)).Should().BeTrue();
        (await _target.UpdateAsync(Step<DefaultModelStep>("default:u-alice:chat"), "ref", _context, cancellationToken)).Should().BeTrue();
        (await _target.UpdateAsync(Step<DatasetStep>("dataset:kb-manuals"), "ds_1", _context, cancellationToken)).Should().BeTrue();
        (await _target.UpdateAsync(Step<AssistantStep>("assistant:dlg-support"), "as_1", _context, cancellationToken)).Should().BeTrue();
        (await _target.UpdateAsync(Step<AgentStep>("agent:cv-qa"), "ag_1", _context, cancellationToken)).Should().BeTrue();
        (await _target.UpdateAsync(Step<DocumentStep>("document:doc-warranty"), "doc_1", _context, cancellationToken)).Should().BeFalse();

        JsonNode.Parse(_transport.Bodies["PATCH /rag/v1/workspaces/ws_1"])!["name"]!.GetValue<string>().Should().Be("Bob's space");
        _transport.Bodies["PUT /rag/v1/default-models/chat"].Should().Be("""{"model":"scripted-chat@fixtureai@scripted"}""");
        _transport.Bodies["PATCH /rag/v1/datasets/ds_1"].Should().NotContain("embeddingModel", "a dataset with chunks keeps its embedding model").And.NotContain("templates");
        _transport.Bodies["PUT /rag/v1/templates/ingestion/import-kbmanuals/draft"].Should().Contain("\"chunkSize\":256", "its own settings are a template, published again");
        _transport.Bodies["POST /rag/v1/templates/ingestion/import-kbmanuals:publish"].Should().Be("""{"draftHash":"h1"}""");
        _transport.Bodies["PUT /rag/v1/datasets/ds_1/templates"].Should().Be("""{"templates":["import-kbmanuals"]}""");
        _transport.Bodies["PUT /rag/v1/assistants/as_1"].Should().Contain("\"datasets\":[\"id-dataset-kb-manuals\"]");
        _transport.Bodies["PUT /rag/v1/agents/ag_1/draft"].Should().Contain("\"datasets\":[\"id-dataset-kb-manuals\"]", "a draft names its datasets by id");
        _transport.Headers["PUT /rag/v1/agents/ag_1/draft"].Should().Be("id-workspace-u-alice");
    }

    [Fact]
    public async Task Datasets__documents__assistants_and_agents_are_made_in_their_workspace()
    {
        _transport.Answer(HttpMethod.Put, "/rag/v1/templates/ingestion/import-kbbob/draft", HttpStatusCode.OK, """{"draftHash":"h2"}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/templates/ingestion/import-kbbob:publish", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/templates/ingestion/import-kbfaq/draft", HttpStatusCode.OK, """{"draftHash":"h3"}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/templates/ingestion/import-kbfaq:publish", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Post, "/rag/v1/datasets", HttpStatusCode.Created, """{"id":"ds_new"}""");
        (await CreateAsync("dataset:kb-bob")).Should().Be("ds_new");
        JsonNode.Parse(_transport.Bodies["POST /rag/v1/datasets"])!["templates"]!.ToJsonString().Should().Be("""["import-kbbob"]""");
        _transport.Headers["PUT /rag/v1/templates/ingestion/import-kbbob/draft"].Should().Be("id-workspace-u-bob");
        _transport.Headers["POST /rag/v1/datasets"].Should().Be("id-workspace-u-bob");

        _transport.Answer(HttpMethod.Post, "/rag/v1/assistants", HttpStatusCode.Created, """{"id":"as_new"}""");
        (await CreateAsync("assistant:dlg-support")).Should().Be("as_new");

        _transport.Answer(HttpMethod.Post, "/rag/v1/agents:import", HttpStatusCode.Created, """{"agent":{"id":"ag_new"},"missing":[{"kind":"tool","name":"web_search"}]}""");
        (await CreateAsync("agent:cv-router")).Should().Be("ag_new");
        var import = JsonNode.Parse(_transport.Bodies["POST /rag/v1/agents:import"])!;
        import["format"]!.GetValue<string>().Should().Be("prismrag.agent/1");
        import["canvas"]!.ToJsonString().Should().Contain("\"datasets\":[\"Support FAQ\"]", "an export names its datasets by name");
        _plan.Report.Unmapped.Should().Contain(finding => finding.Message == "The workspace has no tool 'web_search' that the canvas names; choose one in the agent's checklist.");

        _transport.Answer(HttpMethod.Post, "/rag/v1/datasets", HttpStatusCode.UnprocessableEntity, """{"title":"Check the fields.","code":"validation.failed","errors":{"chunker.chunkSize":["Too big."]}}""");
        var refused = () => CreateAsync("dataset:kb-faq");
        (await refused.Should().ThrowAsync<ImportTargetException>()).WithMessage("POST /rag/v1/datasets answered 422: Check the fields. chunker.chunkSize: Too big. (validation.failed)").Which.Code.Should().Be("validation.failed");

        _transport.Answer(HttpMethod.Post, "/rag/v1/datasets", HttpStatusCode.Created, "{}");
        var nameless = () => CreateAsync("dataset:kb-faq");
        await nameless.Should().ThrowAsync<ImportTargetException>().WithMessage("*without saying its id*");

        var document = Step<DocumentStep>("document:doc-warranty") with { FilePath = Path.Combine(TestExports.Folder, "objects", "nowhere.txt") };
        var lost = () => _target.CreateAsync(document, _context, TestContext.Current.CancellationToken);
        await lost.Should().ThrowAsync<ImportTargetException>().WithMessage("Its original file is not in the export*");
    }

    [Fact]
    public async Task A_document_is_uploaded_and_queued_for_ingestion()
    {
        _transport.Answer(HttpMethod.Post, "/rag/v1/datasets/id-dataset-kb-manuals/uploads", HttpStatusCode.Created, """{"id":"6f9a1c52-7d1e-4b0a-9c55-0a1b2c3d4e5f","maxPartBytes":1048576,"parts":[]}""");
        _transport.Answer(HttpMethod.Put, "/rag/v1/datasets/id-dataset-kb-manuals/uploads/6f9a1c52-7d1e-4b0a-9c55-0a1b2c3d4e5f/parts/1", HttpStatusCode.OK, """{"number":1}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/datasets/id-dataset-kb-manuals/uploads/6f9a1c52-7d1e-4b0a-9c55-0a1b2c3d4e5f/complete", HttpStatusCode.OK, """{"id":"doc_1","datasetId":"id-dataset-kb-manuals","name":"warranty.txt","status":"queued"}""");

        (await CreateAsync("document:doc-warranty")).Should().Be("doc_1");
        _transport.Headers["PUT /rag/v1/datasets/id-dataset-kb-manuals/uploads/6f9a1c52-7d1e-4b0a-9c55-0a1b2c3d4e5f/parts/1"].Should().Be("id-workspace-u-alice");
        _transport.Bodies["POST /rag/v1/datasets/id-dataset-kb-manuals/uploads/6f9a1c52-7d1e-4b0a-9c55-0a1b2c3d4e5f/complete"].Should().Contain("\"autoParse\":true");
        _client.Workspace.Should().BeNull("the workspace is set for the upload only");

        _transport.Answer(HttpMethod.Post, "/rag/v1/datasets/id-dataset-kb-manuals/uploads", HttpStatusCode.Forbidden, """{"type":"about:blank","title":"Forbidden","status":403,"code":"permission.forbidden"}""");
        var refused = () => CreateAsync("document:doc-returns");
        (await refused.Should().ThrowAsync<ImportTargetException>()).Which.Status.Should().Be(403);
    }

    [Fact]
    public async Task A_change_guarded_by_its_entity_tag_is_sent_again_with_the_tag_read_at_that_moment()
    {
        _transport.AnswerOnce(HttpMethod.Patch, "/rag/v1/datasets/ds_1", HttpStatusCode.PreconditionRequired, """{"title":"Send the entity tag.","code":"precondition.required"}""");
        _transport.Answer(HttpMethod.Get, "/rag/v1/datasets/ds_1", HttpStatusCode.OK, """{"id":"ds_1"}""", "\"7\"");
        _transport.Answer(HttpMethod.Patch, "/rag/v1/datasets/ds_1", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/templates/ingestion/import-kbmanuals/draft", HttpStatusCode.OK, """{"draftHash":"h1"}""");
        _transport.Answer(HttpMethod.Post, "/rag/v1/templates/ingestion/import-kbmanuals:publish", HttpStatusCode.OK, "{}");
        _transport.Answer(HttpMethod.Put, "/rag/v1/datasets/ds_1/templates", HttpStatusCode.OK, "{}");

        (await _target.UpdateAsync(Step<DatasetStep>("dataset:kb-manuals"), "ds_1", _context, TestContext.Current.CancellationToken)).Should().BeTrue();

        _transport.Requests.Should().Equal(
            "PUT /rag/v1/templates/ingestion/import-kbmanuals/draft",
            "POST /rag/v1/templates/ingestion/import-kbmanuals:publish",
            "PATCH /rag/v1/datasets/ds_1",
            "GET /rag/v1/datasets/ds_1",
            "PATCH /rag/v1/datasets/ds_1",
            "PUT /rag/v1/datasets/ds_1/templates");
        _transport.IfMatch.Should().Equal(null, null, null, null, "\"7\"", null);

        _transport.AnswerOnce(HttpMethod.Put, "/rag/v1/assistants/as_1", HttpStatusCode.PreconditionRequired, "{}");
        _transport.Answer(HttpMethod.Get, "/rag/v1/assistants/as_1", HttpStatusCode.NotFound, """{"title":"Not found."}""");
        var gone = () => _target.UpdateAsync(Step<AssistantStep>("assistant:dlg-support"), "as_1", _context, TestContext.Current.CancellationToken);
        await gone.Should().ThrowAsync<ImportTargetException>().WithMessage("GET /rag/v1/assistants/as_1 answered 404: Not found.");
    }

    /// <summary>A transport that answers each method and path with what a test scripted, and records what it was sent.</summary>
    private sealed class ScriptedTransport : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body, string? Tag)> _answers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Body)>> _once = new(StringComparer.Ordinal);

        public List<string?> IfMatch { get; } = [];

        public List<string> Requests { get; } = [];

        public Dictionary<string, string> Bodies { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string?> Headers { get; } = new(StringComparer.Ordinal);

        public void Answer(HttpMethod method, string path, HttpStatusCode status, string body, string? tag = null) => _answers[$"{method} {path}"] = (status, body, tag);

        public void AnswerOnce(HttpMethod method, string path, HttpStatusCode status, string body)
        {
            var key = $"{method} {path}";
            if (!_once.TryGetValue(key, out var queue))
            {
                _once[key] = queue = new Queue<(HttpStatusCode Status, string Body)>();
            }

            queue.Enqueue((status, body));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            Requests.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
            Bodies[key] = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Headers[key] = request.Headers.TryGetValues(PrismRagClient.WorkspaceHeader, out var values) ? values.Single() : null;
            IfMatch.Add(request.Headers.IfMatch.FirstOrDefault()?.ToString());
            if (_once.TryGetValue(key, out var queue) && queue.TryDequeue(out var first))
            {
                return Response(first.Status, first.Body, null);
            }

            if (!_answers.TryGetValue(key, out var answer))
            {
                return Response(HttpStatusCode.NotFound, $"{{\"title\":\"No answer scripted for {key}\"}}", null);
            }

            return Response(answer.Status, answer.Body, answer.Tag);
        }

        private static HttpResponseMessage Response(HttpStatusCode status, string body, string? tag)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, status >= HttpStatusCode.BadRequest ? "application/problem+json" : "application/json") };
            if (tag is not null)
            {
                response.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(tag);
            }

            return response;
        }
    }
}
