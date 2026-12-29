using System.Net;
using System.Text.Json;

namespace PrismRag.Templates.Tests;

/// <summary>Applying a RAG profile to a dataset (C5.10, <c>ProfileApplyTests</c>), and the profile catalogue (<c>ProfileCatalogueTests</c>).</summary>
[Trait("Category", "Component")]
public sealed class ProfileApplyTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    private async Task<(Client.PrismRagClient Owner, string Dataset)> DatasetAsync()
    {
        var owner = fixture.NewTenant(out _);
        var (status, created) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = Templates.Name("profiled") });
        status.Should().Be(HttpStatusCode.Created, created.ToString());
        return (owner, created.GetProperty("id").GetString()!);
    }

    private static IEnumerable<JsonElement> Created(JsonElement applied) =>
        applied.GetProperty("templates").EnumerateArray().Where(template => template.GetProperty("created").GetBoolean());

    [Fact]
    public async Task The_defaults__create_no_template__and_pin_the_profile_s_ingestion_templates()
    {
        var (owner, dataset) = await DatasetAsync();
        using var _ = owner;

        var (status, applied) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", new { profile = "builtin/hybrid" });
        var (_, pins) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/templates");

        status.Should().Be(HttpStatusCode.OK, applied.ToString());
        Created(applied).Should().BeEmpty();
        applied.GetProperty("retrieval").GetString().Should().StartWith("builtin/");
        var pinned = applied.GetProperty("ingestionPins").EnumerateArray().Select(pin => pin.GetString()).ToList();
        pinned.Should().NotBeEmpty();
        pins.GetProperty("pins").GetArrayLength().Should().Be(pinned.Count);
    }

    [Fact]
    public async Task A_changed_parameter__creates_one_tenant_template_that_extends_the_built_in__and_applying_again_creates_nothing_new()
    {
        var (owner, dataset) = await DatasetAsync();
        using var _ = owner;
        var body = new { profile = "builtin/hybrid", parameters = new { topK = 5 } };

        var (status, first) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", body);
        var (_, again) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", body);

        status.Should().Be(HttpStatusCode.OK, first.ToString());
        var made = Created(first).Should().ContainSingle().Subject;
        made.GetProperty("kind").GetString().Should().Be("retrieval");
        var reference = made.GetProperty("reference").GetString()!;
        reference.Should().EndWith("@1");
        first.GetProperty("retrieval").GetString().Should().Be(reference);
        Created(again).Should().BeEmpty();
        again.GetProperty("retrieval").GetString().Should().Be(reference);

        var name = reference[..reference.IndexOf('@', StringComparison.Ordinal)];
        var (_, version) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/templates/retrieval/{name}/versions/1?source=true");
        version.ToString().Should().Contain("builtin/hybrid").And.Contain("5");
    }

    [Fact]
    public async Task A_dry_run__writes_nothing__and_invalid_parameters_are_refused_with_their_findings()
    {
        var (owner, dataset) = await DatasetAsync();
        using var _ = owner;

        var (dryStatus, dry) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", new { profile = "builtin/hybrid", parameters = new { topK = 6 }, dryRun = true });
        var (_, pins) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/templates");
        var (invalidStatus, invalid) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", new { profile = "builtin/hybrid", parameters = new { topK = 1000 } });
        var (unknownStatus, _) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", new { profile = "builtin/nothing-like-it" });

        dryStatus.Should().Be(HttpStatusCode.OK, dry.ToString());
        dry.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        var name = Created(dry).Single().GetProperty("reference").GetString()!;
        var (templateStatus, _) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/templates/retrieval/{name}");
        templateStatus.Should().Be(HttpStatusCode.NotFound, "a dry run publishes nothing");
        pins.GetProperty("pins").EnumerateArray().Select(pin => pin.GetProperty("name").GetString()).Should().Equal(["builtin/general"], "a dry run keeps the pin a dataset is created with (C7.1)");
        invalidStatus.Should().Be(HttpStatusCode.UnprocessableEntity, invalid.ToString());
        invalid.GetProperty("findings").GetArrayLength().Should().BePositive();
        unknownStatus.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_graph_profile__wires_its_compilation_under_the_ontology_given__and_the_dataset_keeps_the_profile_and_its_retrieval_template()
    {
        var (owner, dataset) = await DatasetAsync();
        using var _ = owner;

        var (status, applied) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}:apply-profile", new { profile = "builtin/graph", parameters = new { ontology = "builtin/legal@1" } });
        var (_, shown) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}");

        status.Should().Be(HttpStatusCode.OK, applied.ToString());
        var compilation = Created(applied).Single(template => template.GetProperty("kind").GetString() == "compilation").GetProperty("reference").GetString()!;
        var ingestion = applied.GetProperty("ingestionPins").EnumerateArray().Select(pin => pin.GetString()!).Should().ContainSingle().Subject;
        ingestion.Should().NotStartWith("builtin/", "the ingestion template is the profile's, made to name its compilation");
        var (_, compiled) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/templates/compilation/{compilation[..compilation.IndexOf('@', StringComparison.Ordinal)]}/versions/1?source=true");
        compiled.ToString().Should().Contain("\"ontology\":\"builtin/legal@", "the graph compiler builds under the ontology the parameter gives (published, a reference is pinned by its identity)");
        var (_, ingesting) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/templates/ingestion/{ingestion[..ingestion.IndexOf('@', StringComparison.Ordinal)]}/versions/1?source=true");
        ingesting.ToString().Should().Contain($"\"compile\":\"{compilation[..compilation.IndexOf('@', StringComparison.Ordinal)]}@", "an ingestion template compiles what it names in stages.compile");
        var settings = shown.GetProperty("settings");
        settings.GetProperty("profile").GetString().Should().StartWith("builtin/graph@");
        settings.GetProperty("retrievalTemplate").GetString().Should().Be(applied.GetProperty("retrieval").GetString()).And.StartWith("builtin/graph@");
    }

    [Fact]
    public async Task The_catalogue__lists_the_built_in_profiles_with_their_forms__and_agentic_is_unavailable_without_a_retriever()
    {
        using var owner = fixture.NewTenant(out _);

        var (status, profiles) = await Templates.SendAsync(owner, HttpMethod.Get, "api/v1/catalog/profiles");

        status.Should().Be(HttpStatusCode.OK, profiles.ToString());
        var items = profiles.EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);
        items.Keys.Should().BeEquivalentTo("builtin/naive", "builtin/hybrid", "builtin/graph", "builtin/corrective", "builtin/agentic", "builtin/structured", "builtin/wiki");
        items["builtin/hybrid"].GetProperty("available").GetBoolean().Should().BeTrue();
        items["builtin/hybrid"].GetProperty("parameters").GetProperty("properties").TryGetProperty("topK", out _).Should().BeTrue();
        items["builtin/agentic"].GetProperty("available").GetBoolean().Should().BeFalse();
        items["builtin/agentic"].GetProperty("unavailable").GetString().Should().Contain("agentic retriever");
    }
}
