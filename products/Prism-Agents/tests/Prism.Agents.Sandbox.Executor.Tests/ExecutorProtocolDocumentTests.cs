using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Prism.Agents.Sandbox.Executor.Tests;

/// <summary>WP-6.6: the executor's messages are the protocol document's (<c>docs/sandbox-protocol.md</c>): each example reads as the executor's
/// message and writes back unchanged, so that no member of the document is unknown to the executor. The client's side is held to the same
/// examples by the remote provider's tests.</summary>
[Trait("Category", "Unit")]
public sealed partial class ExecutorProtocolDocumentTests
{
    [Fact]
    public void Every_message_matches_the_protocol_documents_examples()
    {
        var examples = Examples();
        RoundTrips<WireHealth>(examples["health-response"]);
        RoundTrips<WireCapabilities>(examples["capabilities-response"]);
        RoundTrips<WireExecute>(examples["execute-request"]);
        RoundTrips<WireExecuteAnswer>(examples["execute-response"]);
        RoundTrips<WireOpen>(examples["open-session-request"]);
        RoundTrips<WireOpenAnswer>(examples["open-session-response"]);
        RoundTrips<WireEnded>(examples["end-session-response"]);
        RoundTrips<WireFileList>(examples["list-files-response"]);
        RoundTrips<WireError>(examples["error-response"]);
    }

    [Fact]
    public void A_level_the_protocol_does_not_name_is_refused_and_an_absent_one_is_the_providers()
    {
        ExecutorProtocol.LevelOf(null).Should().BeNull();
        ExecutorProtocol.LevelOf("virtual-machine").Should().Be(SandboxIsolation.VirtualMachine);
        var unknown = () => ExecutorProtocol.LevelOf("a-level-of-tomorrow");
        unknown.Should().Throw<ExecutorRefusal>().Which.Status.Should().Be(System.Net.HttpStatusCode.BadRequest);
        ExecutorProtocol.NameOf(SandboxIsolation.None).Should().Be("shared-kernel", "the executor never claims less than it is");
    }

    private static void RoundTrips<T>(JsonNode example)
    {
        var read = JsonSerializer.Deserialize<T>(example.ToJsonString(), ExecutorProtocol.Json);
        read.Should().NotBeNull();
        var written = JsonNode.Parse(JsonSerializer.Serialize(read, ExecutorProtocol.Json))!;
        JsonNode.DeepEquals(Normalised(example), Normalised(written)).Should().BeTrue($"{typeof(T).Name} writes the document's example back unchanged:\n{example.ToJsonString()}\n{written.ToJsonString()}");
    }

    private static JsonNode? Normalised(JsonNode? node) => node switch
    {
        JsonObject json => new JsonObject(json.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Normalised(p.Value)))),
        JsonArray array => new JsonArray([.. array.Select(Normalised)]),
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => JsonValue.Create(value.GetValue<decimal>()),
        _ => node?.DeepClone(),
    };

    private static Dictionary<string, JsonNode> Examples()
    {
        var text = File.ReadAllText(Path.Combine(Root(), "products", "Prism-Agents", "docs", "sandbox-protocol.md")).ReplaceLineEndings("\n");
        return Example().Matches(text).ToDictionary(m => m.Groups[1].Value, m => JsonNode.Parse(m.Groups[2].Value)!, StringComparer.Ordinal);
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "products", "Prism-Agents", "docs", "sandbox-protocol.md")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The protocol document was not found above the test's directory.");
    }

    [GeneratedRegex(@"<!-- example: ([a-z-]+) -->\n```json\n(.*?)\n```", RegexOptions.Singleline)]
    private static partial Regex Example();
}
