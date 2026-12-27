using System.Text.Json;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>The embedded schemas of 2.0 (T5.1): the document's, and each kind's settings (L01, section 2.1).</summary>
public sealed class CanvasSchemaTests
{
    public static TheoryData<CanvasKind, string> GoodSettings => new()
    {
        { CanvasKind.Agent, "{}" },
        { CanvasKind.Team, """{"pattern":"supervisor"}""" },
        { CanvasKind.Team, """{"pattern":"group","maxTurns":8,"limits":{"maxAgents":4,"maxActiveTime":"00:10:00","maxCost":0.5}}""" },
        { CanvasKind.Flow, "{}" },
        { CanvasKind.Flow, """{"limits":{"maxSteps":500,"maxActiveTime":"1.00:00:00","maxTokens":100000}}""" },
        { CanvasKind.Context, "{}" },
        { CanvasKind.Context, """{"binding":"main"}""" },
    };

    public static TheoryData<CanvasKind, string, string> BadSettings => new()
    {
        { CanvasKind.Agent, """{"model":"default"}""", "/settings/model" },
        { CanvasKind.Team, "{}", "/settings/pattern" },
        { CanvasKind.Team, """{"pattern":"mob"}""", "/settings/pattern" },
        { CanvasKind.Team, """{"pattern":"group","maxTurns":1}""", "/settings/maxTurns" },
        { CanvasKind.Team, """{"pattern":"group","maxTurns":101}""", "/settings/maxTurns" },
        { CanvasKind.Team, """{"pattern":"group","maxTurns":2.5}""", "/settings/maxTurns" },
        { CanvasKind.Flow, """{"limits":{"maxSteps":0}}""", "/settings/limits/maxSteps" },
        { CanvasKind.Flow, """{"limits":{"maxActiveTime":"30 minutes"}}""", "/settings/limits/maxActiveTime" },
        { CanvasKind.Flow, """{"limits":{"maxMinutes":30}}""", "/settings/limits/maxMinutes" },
        { CanvasKind.Flow, """{"pattern":"supervisor"}""", "/settings/pattern" },
        { CanvasKind.Context, """{"binding":"Main Binding"}""", "/settings/binding" },
        { CanvasKind.Context, """{"binding":"main","dataset":"x"}""", "/settings/dataset" },
    };

    [Theory]
    [MemberData(nameof(GoodSettings))]
    public void Settings_a_kind_allows_hold(CanvasKind kind, string settings)
    {
        CanvasSchema.CheckSettings(kind, JsonElement.Parse(settings)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(BadSettings))]
    public void Settings_a_kind_does_not_allow_are_faults_at_their_place(CanvasKind kind, string settings, string pointer)
    {
        CanvasSchema.CheckSettings(kind, JsonElement.Parse(settings)).Select(f => f.Pointer).Should().Contain(pointer);
    }

    [Fact]
    public void Each_kind_has_its_settings_schema_and_the_document_has_one()
    {
        foreach (var kind in Enum.GetValues<CanvasKind>())
        {
            CanvasSchema.SettingsOf(kind).GetProperty("$id").GetString().Should().EndWith("/settings/" + CanvasSchema.Name(kind));
        }

        CanvasSchema.Document.GetProperty("$id").GetString().Should().EndWith("/canvas/2.0");
        var unknown = () => CanvasSchema.SettingsOf((CanvasKind)9);
        unknown.Should().Throw<ArgumentOutOfRangeException>();
        var unnamed = () => CanvasSchema.Name((CanvasKind)9);
        unnamed.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void A_documents_unknown_members_are_allowed_by_its_schema()
    {
        CanvasSchema.CheckDocument(JsonElement.Parse("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"b","z":1}],"edges":[],"q":[]}""")).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("$", "")]
    [InlineData("$.nodes[0].id", "/nodes/0/id")]
    [InlineData("$.variables.environment[12]", "/variables/environment/12")]
    [InlineData("$['a/b']['c~d']", "/a~1b/c~0d")]
    public void A_path_is_turned_into_a_json_pointer(string? path, string pointer)
    {
        CanvasSchema.Pointer(path).Should().Be(pointer);
    }
}
