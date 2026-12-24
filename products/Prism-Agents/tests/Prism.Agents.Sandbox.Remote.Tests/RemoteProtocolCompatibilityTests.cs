using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prism.Agents.Testing.Sandbox;
using static Prism.Agents.Sandbox.Remote.Tests.RemoteRig;

namespace Prism.Agents.Sandbox.Remote.Tests;

/// <summary>WP-6.5: the versions of the remote sandbox protocol (design 10, sections 8.2 and 8.3; SBX-13): negotiation picks 1.1 with a 1.1
/// executor; a 1.0 executor is refused by default and accepted with the option, with fewer capabilities; an unknown newer version falls to 1.1;
/// every message of the client and of the executor matches the protocol document's examples.</summary>
[Trait("Category", "Component")]
public sealed partial class RemoteProtocolCompatibilityTests
{
    [Fact]
    public async Task Negotiation_picks_1_1_with_a_1_1_executor()
    {
        await using var executor = await ExecutorServer.StartAsync();
        using var provider = Provider(executor.Address);
        provider.Descriptor.Capabilities.Should().HaveFlag(SandboxCapabilities.Sessions, "before it has asked, the provider declares what 1.1 can carry");

        (await provider.ProbeIsolationAsync(Ct)).Should().Be(SandboxIsolation.UserSpaceKernel);
        provider.Descriptor.Capabilities.Should().Be(SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.Sessions | SandboxCapabilities.StreamedFiles,
            "the executor enforces no network list");
        provider.Descriptor.Languages.Should().Equal(FakeSandboxProvider.Language);
        provider.Descriptor.Endpoint.Should().Be(executor.Address.GetLeftPart(UriPartial.Authority));
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        (await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print hello"), Ct)).StandardOutput.Should().Be("hello\n");
    }

    [Fact]
    public async Task A_1_0_executor_is_refused_by_default()
    {
        await using var stub = await StubExecutor.Protocol10Async();
        using var provider = Provider(stub.Address);
        var probe = async () => await provider.ProbeIsolationAsync(Ct);
        var refusal = (await probe.Should().ThrowAsync<AgentException>()).Which;
        refusal.Error.Code.Should().Be(AgentErrorCodes.SandboxControlUnavailable);
        refusal.Error.Metadata!["control"].Should().Be("protocol");
        refusal.Message.Should().Contain("AllowProtocol10");
        stub.Requests.Should().NotContain(r => r.Path == "/execute", "nothing is sent to run");
    }

    [Fact]
    public async Task A_1_0_executor_is_accepted_with_the_option_with_fewer_capabilities_at_the_shared_kernel_level()
    {
        await using var stub = await StubExecutor.Protocol10Async();
        using var provider = Provider(stub.Address, o => o.AllowProtocol10 = true);
        (await provider.ProbeIsolationAsync(Ct)).Should().Be(SandboxIsolation.SharedKernel, "an executor that reports no level is shared kernel");
        provider.Descriptor.Capabilities.Should().Be(SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput);

        var higher = async () => await provider.AcquireAsync(Spec(minimum: SandboxIsolation.UserSpaceKernel), Ct);
        (await higher.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SandboxIsolationTooLow);
        var network = async () => await provider.AcquireAsync(Spec(network: new SandboxNetwork { Destinations = [new SandboxDestination("example.org", 443)] }), Ct);
        (await network.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SandboxControlUnavailable);

        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        (sandbox.IsNew, sandbox.Isolation, sandbox.ImageDigest).Should().Be((true, SandboxIsolation.SharedKernel, string.Empty));
        var execution = await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print hello"), Ct);
        execution.StandardOutput.Should().Be("hello from 1.0\n");
        var sent = JsonNode.Parse(stub.Requests.Single(r => r.Path == "/execute").Body)!;
        (sent["timeoutMs"]!.GetValue<long>(), sent["memoryBytes"]!.GetValue<long>(), sent["allowNetwork"]!.GetValue<bool>()).Should().Be((60_000, 512L * 1024 * 1024, false),
            "the two limits of 1.0 are carried as 1.0 names them");
    }

    [Theory]
    [InlineData("1.4", null)]
    [InlineData("2.0", """["1.1","2.0"]""")]
    public async Task An_unknown_newer_version_falls_to_1_1(string version, string? versions)
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(version, versions));
        using var provider = Provider(stub.Address);
        await using var sandbox = await provider.AcquireAsync(Spec(), Ct);
        await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print hello"), Ct);
        stub.Requests.Should().OnlyContain(r => r.Version == "1.1", "the client speaks 1.1 to a newer executor");
    }

    [Theory]
    [InlineData("2.0", null)]
    [InlineData("1.0", null)]
    [InlineData("one", null)]
    public async Task A_version_the_client_cannot_speak_is_refused(string version, string? versions)
    {
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities(version, versions));
        using var provider = Provider(stub.Address, o => o.AllowProtocol10 = true);
        var probe = async () => await provider.ProbeIsolationAsync(Ct);
        (await probe.Should().ThrowAsync<AgentException>()).Which.Error.Metadata!["control"].Should().Be("protocol");
    }

    [Fact]
    public async Task Every_message_matches_the_protocol_documents_examples()
    {
        var examples = Examples();
        examples.Keys.Should().BeEquivalentTo([
            "health-response", "capabilities-response", "execute-request", "execute-response", "open-session-request", "open-session-response",
            "end-session-response", "list-files-response", "error-response",
        ]);

        // Each example reads as the client's message and writes back unchanged: no member is unknown to the client. The executor's side is
        // held to the same examples by its own tests (ExecutorProtocolDocumentTests).
        RoundTrips<HealthAnswer>(examples["health-response"], RemoteProtocol.Json);
        RoundTrips<CapabilitiesAnswer>(examples["capabilities-response"], RemoteProtocol.Json);
        RoundTrips<ExecuteMessage>(examples["execute-request"], RemoteProtocol.Json);
        RoundTrips<ExecuteAnswer>(examples["execute-response"], RemoteProtocol.Json);
        RoundTrips<OpenSessionMessage>(examples["open-session-request"], RemoteProtocol.Json, partial: true);
        RoundTrips<OpenSessionAnswer>(examples["open-session-response"], RemoteProtocol.Json);
        RoundTrips<EndSessionAnswer>(examples["end-session-response"], RemoteProtocol.Json);
        RoundTrips<FileListAnswer>(examples["list-files-response"], RemoteProtocol.Json);
        RoundTrips<ErrorAnswer>(examples["error-response"], RemoteProtocol.Json);
    }

    [Fact]
    public async Task What_the_client_sends_has_the_names_of_the_documents_examples()
    {
        var examples = Examples();
        await using var stub = await StubExecutor.WithCapabilitiesAsync(StubExecutor.Capabilities());
        using var provider = Provider(stub.Address);
        await using (var sandbox = await provider.AcquireAsync(Spec(), Ct))
        {
            await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "print hello"), Ct);
        }

        Names(JsonNode.Parse(stub.Requests.Single(r => r.Method == "POST" && r.Path.StartsWith("/sessions/", StringComparison.Ordinal)).Body)!)
            .Should().BeSubsetOf(Names(examples["open-session-request"]).Concat(Names(examples["execute-request"])));
        Names(JsonNode.Parse(stub.Requests.Single(r => r.Path == "/execute").Body)!).Should().BeSubsetOf(Names(examples["execute-request"]));
        stub.Requests.Should().OnlyContain(r => r.Authorization == "Bearer " + Token, "every request carries the token from the secret provider");
        var session = stub.Requests.Single(r => r.Path.StartsWith("/sessions/", StringComparison.Ordinal)).Path["/sessions/".Length..];
        session.Should().MatchRegex("^[0-9a-f]{64}$", "the session id is a hash, so the executor learns neither the tenant nor the session");
    }

    private static void RoundTrips<T>(JsonNode example, JsonSerializerOptions options, bool partial = false)
    {
        var read = JsonSerializer.Deserialize<T>(example.ToJsonString(), options);
        read.Should().NotBeNull();
        var written = JsonNode.Parse(JsonSerializer.Serialize(read, options))!;
        foreach (var name in Names(example))
        {
            Names(written).Should().Contain(name, $"{typeof(T).Name} carries the member '{name}' of the document's example");
        }

        if (!partial)
        {
            JsonNode.DeepEquals(Normalised(example), Normalised(written)).Should().BeTrue($"{typeof(T).Name} writes the document's example back unchanged:\n{example.ToJsonString()}\n{written.ToJsonString()}");
        }
    }

    // The names of the members, nested ones as paths.
    private static IEnumerable<string> Names(JsonNode node, string prefix = "")
    {
        if (node is not JsonObject json)
        {
            yield break;
        }

        foreach (var (key, value) in json)
        {
            yield return prefix + key;
            if (value is JsonObject && key is not "inputs" and not "result")
            {
                foreach (var nested in Names(value, prefix + key + "."))
                {
                    yield return nested;
                }
            }
        }
    }

    // Numbers compared as numbers, so that 1 and 1.0 are one value.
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
