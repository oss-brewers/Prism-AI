using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Design.Gallery;
using Prism.Studio.Extensions;
using Prism.Studio.Extensions.Testing;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>What the gallery's tests share: a server whose context plane is a fake bound to <c>main</c> (or none), and a tool source of the kind
/// <c>builtin</c> that seeds <c>http-fetch</c>, as the runtime pack's does.</summary>
internal static class Galleries
{
    public static readonly string[] Six = ["agent-with-tools", "corrective-rag", "document-extraction", "document-qa", "graphrag-research", "supervised-team"];

    public static readonly string[] WithoutContext = ["agent-with-tools", "supervised-team"];

    public static Task<ServerRig> RigAsync(PostgreSqlFixture postgres, bool context = true, Action<IServiceCollection>? configure = null) =>
        ServerRig.CreateAsync(postgres, configure: services =>
        {
            if (context)
            {
                services.AddSingleton<IContextPlane>(new FakeContextPlane().Bind(ServerRig.Acme, "main"));
            }

            services.AddSingleton<IToolSource, BuiltinStub>();
            configure?.Invoke(services);
        });

    /// <summary>The errors of validating each design of a solution's drafts, as <c>design: code pointer</c>.</summary>
    public static async Task<(List<string> Designs, List<string> Errors)> ValidateAsync(ServerRig rig, string solution, string key = ServerRig.Admin)
    {
        var (_, listed) = await rig.SendAsync(HttpMethod.Get, $"solutions/{solution}/designs", key);
        var designs = new List<string>();
        var errors = new List<string>();
        foreach (var design in listed.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("slug").GetString()!))
        {
            designs.Add($"{solution}/{design}");
            var (_, draft) = await rig.SendAsync(HttpMethod.Get, $"solutions/{solution}/designs/{design}/draft", key);
            var (response, checklist) = await rig.SendAsync(HttpMethod.Post, $"solutions/{solution}/designs/{design}/draft:validate", key,
                new { baseHash = draft.GetProperty("documentHash").GetString() });
            response.StatusCode.Should().Be(HttpStatusCode.OK, checklist.ToString());
            errors.AddRange(checklist.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("severity").GetString() == "error")
                .Select(f => $"{design}: {f.GetProperty("code").GetString()} {f.GetProperty("pointer").GetString()} {f}"));
        }

        return (designs, errors);
    }

    /// <summary>The runtime pack's <c>builtin</c> source as the catalogue sees it: its ready-made <c>http-fetch</c>.</summary>
    public sealed class BuiltinStub : IToolSource
    {
        public string Kind => "builtin";

        public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object","required":["tool"],"properties":{"tool":{"type":"string"}}}""");

        public IReadOnlyList<BuiltinTool> BuiltIns { get; } =
        [
            new("http-fetch", JsonElement.Parse("""{"tool":"http_fetch"}"""), new ToolDescriptorPlan
            {
                Name = "http_fetch", Description = "Fetches a page.", ParameterSchema = JsonElement.Parse("""{"type":"object","properties":{"url":{"type":"string"}}}"""), Risk = "ReadOnly",
            }),
        ];

        public ValueTask<Microsoft.Extensions.AI.AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => ValueTask.FromResult(new ToolTestResult(true, "stubbed"));
    }
}

/// <summary>T12.2: the gallery's routes (design 08, section 2.2). With a context plane the six templates of STU-SOL-2 are listed, each by its entry
/// design's kind and document; a solution is created from one as an import, its designs drafts that validate; a workspace adds and removes its own
/// templates from a solution's package; an operator's file and an extension's source join the list; and only an administrator changes the list.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class GalleryRoutesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task With_a_context_plane_the_six_templates_are_listed_each_by_its_entry_designs_kind_and_document()
    {
        await using var rig = await Galleries.RigAsync(postgres);

        var (response, page) = await rig.SendAsync(HttpMethod.Get, "gallery");

        response.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("id").GetString()).Should().BeEquivalentTo(Galleries.Six);
        items.Should().OnlyContain(i => i.GetProperty("source").GetString() == "studio" && i.GetProperty("description").GetString()!.Length > 0);
        var qa = items.Single(i => i.GetProperty("id").GetString() == "document-qa");
        qa.GetProperty("kind").GetString().Should().Be("agent");
        qa.GetProperty("document").GetProperty("kind").GetString().Should().Be("agent");
        qa.GetProperty("requires").EnumerateArray().Select(r => r.GetString()).Should().Equal("context");
        qa.GetProperty("designs").EnumerateArray().Select(d => d.GetProperty("slug").GetString()).Should().Equal("documents", "assistant");
        qa.GetProperty("asks").GetProperty("bindings").EnumerateArray().Select(b => b.GetString()).Should().Equal("main");
        qa.GetProperty("asks").GetProperty("models").EnumerateArray().Select(b => b.GetString()).Should().Equal("default");
        items.Single(i => i.GetProperty("id").GetString() == "supervised-team").GetProperty("kind").GetString().Should().Be("team");

        var (_, context) = await rig.SendAsync(HttpMethod.Get, "gallery?kind=context");
        context.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).Should().Equal("document-extraction");
        (await rig.SendAsync(HttpMethod.Get, "gallery?kind=poem")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Get, "gallery", key: null)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_solution_is_created_from_a_template_as_an_import_and_its_drafts_validate_without_an_error()
    {
        await using var rig = await Galleries.RigAsync(postgres);

        // A builder who signed in: a development key's subject owns nothing it makes, so the signed-in person stands in for a builder here.
        var (builder, id) = await WorkspaceRoutesTests.SignUpAsync(rig, "Bea");
        await WorkspaceRoutesTests.MemberAsync(rig, id, "builder");
        var (created, solution) = await builder.SendAsync(HttpMethod.Post, "/api/v1/workspaces/acme/solutions:from-template", new { template = "supervised-team", name = "Help desk" });

        created.StatusCode.Should().Be(HttpStatusCode.Created, solution.ToString());
        solution.GetProperty("slug").GetString().Should().Be("help-desk");
        solution.GetProperty("name").GetString().Should().Be("Help desk");
        solution.GetProperty("designs").GetInt32().Should().Be(4);
        var (designs, errors) = await Galleries.ValidateAsync(rig, "help-desk");
        designs.Should().BeEquivalentTo(["help-desk/supervisor", "help-desk/researcher", "help-desk/writer", "help-desk/team"]);
        errors.Should().BeEmpty();

        // The same name again: the next free slug.
        var (again, second) = await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "supervised-team", name = "Help desk" });
        again.StatusCode.Should().Be(HttpStatusCode.Created, second.ToString());
        second.GetProperty("slug").GetString().Should().Be("help-desk-2");

        // The short form: a binding the template names that the workspace lacks is its one binding.
        var (qa, layer) = await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "document-qa", name = "Answers", slug = "answers" });
        qa.StatusCode.Should().Be(HttpStatusCode.Created, layer.ToString());
        var (_, draft) = await rig.SendAsync(HttpMethod.Get, "solutions/answers/designs/documents/draft", ServerRig.Admin);
        draft.GetProperty("document").GetProperty("settings").GetProperty("binding").GetString().Should().Be("main");

        foreach (var (body, status) in new (object, HttpStatusCode)[]
                 {
                     (new { template = "no-such-template", name = "X" }, HttpStatusCode.NotFound),
                     (new { name = "X" }, HttpStatusCode.BadRequest),
                     (new { template = "supervised-team" }, HttpStatusCode.BadRequest),
                     (new { template = "supervised-team", name = "X", slug = "Not A Slug" }, HttpStatusCode.BadRequest),
                 })
        {
            (await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Builder, body)).Response.StatusCode.Should().Be(status, JsonSerializer.Serialize(body));
        }

        (await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Viewer, new { template = "supervised-team", name = "Viewer's" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_workspace_adds_and_removes_its_own_templates_from_a_solutions_package_and_only_an_administrator_may()
    {
        await using var rig = await Galleries.RigAsync(postgres);
        await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "agent-with-tools", name = "Concierge", slug = "concierge" });
        var (_, exported) = await rig.SendAsync(HttpMethod.Post, "solutions/concierge:export", ServerRig.Admin, new { });
        var blob = exported.GetProperty("result").GetProperty("blob").GetString();

        (await rig.SendAsync(HttpMethod.Post, "gallery", ServerRig.Builder, new { blob })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (added, template) = await rig.SendAsync(HttpMethod.Post, "gallery", ServerRig.Admin, new { blob, category = "front desk" });

        added.StatusCode.Should().Be(HttpStatusCode.Created, template.ToString());
        template.GetProperty("id").GetString().Should().Be("concierge");
        template.GetProperty("source").GetString().Should().Be("workspace");
        template.GetProperty("category").GetString().Should().Be("front desk");
        var (_, page) = await rig.SendAsync(HttpMethod.Get, "gallery");
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).Should().Contain("concierge").And.HaveCount(7);
        (await rig.SendAsync(HttpMethod.Post, "gallery", ServerRig.Admin, new { blob })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the id is taken");

        var (made, copy) = await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "concierge", name = "Second concierge" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, copy.ToString());
        copy.GetProperty("slug").GetString().Should().Be("second-concierge");

        (await rig.SendAsync(HttpMethod.Delete, "gallery/concierge", ServerRig.Builder)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Delete, "gallery/document-qa", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a built-in template is the deployment's");
        (await rig.SendAsync(HttpMethod.Delete, "gallery/concierge", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, "gallery/concierge", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        foreach (var body in new object[] { new { }, new { blob = "not base64!" }, new { blob = Convert.ToBase64String("not a zip"u8.ToArray()) }, new { blob, category = "" } })
        {
            ((int)(await rig.SendAsync(HttpMethod.Post, "gallery", ServerRig.Admin, body)).Response.StatusCode).Should().BeOneOf(400, 422);
        }
    }

    [Fact]
    public async Task An_operators_file_and_an_extensions_source_join_the_list_and_a_file_that_is_not_a_package_is_left_out()
    {
        var folder = Directory.CreateTempSubdirectory("prism-gallery-");
        try
        {
            var builtIn = BuiltInTemplates.Instance.Templates.Single(t => t.Id == "agent-with-tools");
            var bytes = TemplatePackages.Bytes(builtIn);
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "operator.zip"), Rename(bytes, "operator-agent"), TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "broken.zip"), "not a package", TestContext.Current.CancellationToken);
            var options = new GalleryOptions();
            options.Files.Add(folder.FullName);
            options.Files.Add(Path.Combine(folder.FullName, "missing.zip"));
            var extension = new SolutionTemplate("extension-agent", "Extension agent", "From a package.") { OpenPackage = () => new MemoryStream(Rename(bytes, "extension-agent")) };
            await using var rig = await Galleries.RigAsync(postgres, configure: s =>
            {
                s.AddSingleton(options);
                s.AddSingleton<ISolutionTemplateSource>(new Source(extension));
            });

            var (_, page) = await rig.SendAsync(HttpMethod.Get, "gallery");

            var items = page.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetString()!, i => i.GetProperty("source").GetString());
            items.Should().Contain("operator-agent", "file").And.Contain("extension-agent", "extension").And.HaveCount(8);
            var (made, solution) = await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "operator-agent", name = "From a file" });
            made.StatusCode.Should().Be(HttpStatusCode.Created, solution.ToString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_package_that_is_not_one_solutions_is_not_a_template()
    {
        TemplatePackages.From("x"u8.ToArray()).Problem.Should().NotBeNull();
        var bytes = TemplatePackages.Bytes(BuiltInTemplates.Instance.Templates[0]);
        TemplatePackages.From(Rename(bytes, "Not An Id")).Problem.Should().Contain("identifier");
        new FileTemplates(new GalleryOptions(), NullLogger<FileTemplates>.Instance).Templates.Should().BeEmpty();
    }

    // The package with the gallery's identifier changed.
    internal static byte[] Rename(byte[] bytes, string id)
    {
        var (content, _) = Prism.Studio.Design.Packages.PackageArchive.Read(bytes);
        var files = content!.Entries.Where(e => e.Key != "manifest.json").ToDictionary(e => e.Key, e => e.Value);
        return Prism.Studio.Design.Packages.PackageArchive.Write(content.Manifest with { Gallery = new Prism.Studio.Design.Packages.PackageGallery { Id = id } }, files);
    }

    private sealed class Source(params SolutionTemplate[] templates) : ISolutionTemplateSource
    {
        public IReadOnlyList<SolutionTemplate> Templates { get; } = templates;
    }
}

/// <summary>T12.2, without a context plane (STU-PLT-4; test-without-context): the two templates that need no context layer are listed and the four
/// that need one are not, and cannot be used.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class GalleryWithoutContextTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Two_templates_are_listed_and_four_are_not()
    {
        await using var rig = await Galleries.RigAsync(postgres, context: false);

        var (_, capabilities) = await rig.SendAsync(HttpMethod.Get, "catalog/capabilities");
        capabilities.GetProperty("context").GetBoolean().Should().BeFalse();
        var (_, page) = await rig.SendAsync(HttpMethod.Get, "gallery");

        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).Should().BeEquivalentTo(Galleries.WithoutContext);
        (await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Builder, new { template = "document-qa", name = "Answers" })).Response.StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        var (made, solution) = await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "agent-with-tools", name = "Concierge" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, solution.ToString());
        (await Galleries.ValidateAsync(rig, "concierge")).Errors.Should().BeEmpty();
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_CONTEXT") == "absent")
        {
            AppDomain.CurrentDomain.GetAssemblies().Should().NotContain(a => a.GetName().Name == "Prism.Studio.Planes.Context");
        }
    }
}

/// <summary>TCK-TEMPLATE over Studio's own templates: each imports into an empty workspace of this server, with a fake context plane bound to
/// <c>main</c>, and validates without an error.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class BuiltInTemplateConformance(PostgreSqlFixture postgres)
    : SolutionTemplateConformanceTests<BuiltInTemplateConformance.Templates>(new Templates(postgres))
{
    public sealed class Templates(PostgreSqlFixture postgres) : SolutionTemplateFixture
    {
        public override ISolutionTemplateSource Source => BuiltInTemplates.Instance;

        public override Func<SolutionTemplate, CancellationToken, Task<TemplateImport>> Import => async (template, ct) =>
        {
            await using var rig = await Galleries.RigAsync(postgres);
            var (made, solution) = await rig.SendAsync(HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = template.Id, name = template.Name, slug = "imported" });
            made.StatusCode.Should().Be(HttpStatusCode.Created, solution.ToString());
            var (designs, errors) = await Galleries.ValidateAsync(rig, "imported");
            return new TemplateImport(designs, errors);
        };
    }
}
