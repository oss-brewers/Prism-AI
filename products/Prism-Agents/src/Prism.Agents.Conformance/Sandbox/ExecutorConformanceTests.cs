using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Xunit;

namespace Prism.Agents.Conformance.Sandbox;

/// <summary>What an executor supplies to run <c>TCK-EXECUTOR</c>: its address, a token it accepts, a client, and the suite's programs in a
/// language it runs. The executor is driven over HTTP alone, as any client drives it.</summary>
public interface IExecutorFixture
{
    /// <summary>The executor's base address, ending with a slash.</summary>
    Uri Address { get; }

    /// <summary>A bearer token the executor accepts.</summary>
    string Token { get; }

    /// <summary>A client that reaches the executor; the suite sets the headers of each request itself.</summary>
    HttpClient Client { get; }

    /// <summary>The programs, in a language the executor runs.</summary>
    SandboxPrograms Programs { get; }
}

/// <summary><c>TCK-EXECUTOR</c> (design 10, section 16; <c>docs/sandbox-protocol.md</c>): the suite for any executor that speaks the remote
/// sandbox protocol, driven over HTTP. It checks protocol 1.0 on every executor: health, an execution's output, exit code, result, time limit and
/// inline files, the refusals of a request without a valid token, of an unknown language and of a body that is not JSON, and that unknown members
/// are ignored. Where the executor claims 1.1 it checks the capabilities, what each answer reports, the refusal of a limit above the executor's
/// most and of a network list it cannot enforce, sessions, the file routes and the end of a session. A case that needs what the executor does
/// not claim is skipped, with the reason.</summary>
/// <typeparam name="TFixture">The executor's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract class ExecutorConformanceTests<TFixture>(TFixture fixture)
    where TFixture : IExecutorFixture
{
    private const string DynamicSkip = "$XunitDynamicSkip$";

    /// <summary>The executor's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SandboxPrograms Programs => Fixture.Programs;

    /// <summary>Health answers 200 with the languages, among them the fixture's.</summary>
    [Fact]
    public async Task Health_names_the_languages()
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "health");
        status.Should().Be(HttpStatusCode.OK);
        body!["languages"]!.AsArray().Select(l => l!.GetValue<string>()).Should().Contain(Programs.Language);
    }

    /// <summary>A request with no token, or with a token the executor does not know, is answered 401 with an error, and runs nothing.</summary>
    [Fact]
    public async Task A_request_without_a_valid_token_is_refused_and_creates_nothing()
    {
        var session = NewSessionId();
        foreach (var token in new string?[] { null, "not-" + Fixture.Token })
        {
            var (status, body) = await SendAsync(HttpMethod.Post, "execute", Execute(Programs.WriteFile, session: session), token: token, withToken: token is not null);
            status.Should().Be(HttpStatusCode.Unauthorized);
            body!["error"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
            body.ToJsonString().Should().NotContain(Fixture.Token, "an error names no credential");
        }

        if (await ClaimsAsync("sessions"))
        {
            var (listed, _) = await SendAsync(HttpMethod.Get, $"sessions/{session}/files");
            listed.Should().Be(HttpStatusCode.NotFound, "the refused request opened no session");
        }
    }

    /// <summary>A program's output and exit code are returned.</summary>
    [Fact]
    public async Task An_execution_returns_the_programs_output()
    {
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", Execute(Programs.PrintHello));
        status.Should().Be(HttpStatusCode.OK);
        (body!["exitCode"]!.GetValue<int>(), body["stdout"]!.GetValue<string>().Trim(), body["timedOut"]!.GetValue<bool>()).Should().Be((0, "hello", false));
        body["durationMs"]!.GetValue<double>().Should().BeGreaterThanOrEqualTo(0);
    }

    /// <summary>A program that fails is an answer of 200 with its exit code and its error stream.</summary>
    [Fact]
    public async Task A_failing_program_is_an_answer_with_its_exit_code()
    {
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", Execute(Programs.ExitThree));
        status.Should().Be(HttpStatusCode.OK);
        body!["exitCode"]!.GetValue<int>().Should().Be(3);
        body["stderr"]!.GetValue<string>().Should().NotBeEmpty();
    }

    /// <summary>The inputs reach the program, and what it returns is the result.</summary>
    [Fact]
    public async Task The_result_comes_from_the_inputs()
    {
        var message = Execute(Programs.ReturnInput);
        message["inputs"] = new JsonObject { ["value"] = new JsonObject { ["n"] = 42, ["word"] = "forty-two" } };
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", message);
        status.Should().Be(HttpStatusCode.OK);
        JsonNode.DeepEquals(body!["result"], JsonNode.Parse("""{"n":42,"word":"forty-two"}""")).Should().BeTrue();
    }

    /// <summary>A program is stopped at its time limit, and the answer says so.</summary>
    [Fact]
    public async Task A_program_is_stopped_at_its_time_limit()
    {
        var message = Execute(Programs.RunForever);
        message["timeoutMs"] = 1500;
        var started = TimeProvider.System.GetTimestamp();
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", message);
        status.Should().Be(HttpStatusCode.OK);
        body!["timedOut"]!.GetValue<bool>().Should().BeTrue();
        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(60));
    }

    /// <summary>Files sent inline are in the work folder, and the files a program writes come back inline when no session is named.</summary>
    [Fact]
    public async Task Files_travel_inline_in_and_out()
    {
        var message = Execute(Programs.ReadFile);
        message["files"] = new JsonArray(new JsonObject { ["name"] = "in.txt", ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("carried")) });
        var (_, read) = await SendAsync(HttpMethod.Post, "execute", message);
        read!["stdout"]!.GetValue<string>().Should().Contain("carried");

        var (_, written) = await SendAsync(HttpMethod.Post, "execute", Execute(Programs.WriteFile));
        var file = written!["files"]!.AsArray().Single(f => f!["name"]!.GetValue<string>() == "out.txt");
        Encoding.UTF8.GetString(Convert.FromBase64String(file!["content"]!.GetValue<string>())).Should().Be("done");
    }

    /// <summary>A language the executor does not run is refused with 400, and so is a body that is not JSON.</summary>
    [Fact]
    public async Task An_unknown_language_and_a_body_that_is_not_JSON_are_refused()
    {
        var message = Execute(Programs.PrintHello);
        message["language"] = "cobol-1959";
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", message);
        status.Should().Be(HttpStatusCode.BadRequest);
        body!["error"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();

        using var request = Request(HttpMethod.Post, "execute");
        request.Content = new StringContent("{ not json", Encoding.UTF8, "application/json");
        using var response = await Fixture.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>Members the executor does not know are ignored (protocol, section 1).</summary>
    [Fact]
    public async Task Unknown_members_are_ignored()
    {
        var message = Execute(Programs.PrintHello);
        message["aMemberOfAFutureVersion"] = new JsonObject { ["nested"] = true };
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", message);
        status.Should().Be(HttpStatusCode.OK);
        body!["stdout"]!.GetValue<string>().Trim().Should().Be("hello");
    }

    /// <summary>The capabilities of 1.1: the version, a level of the protocol's, the languages, and positive limits.</summary>
    [Fact]
    public async Task The_capabilities_name_the_version_the_level_and_the_limits()
    {
        var capabilities = await CapabilitiesAsync() ?? Skip<JsonObject>("the executor speaks protocol 1.0");
        Version.Parse(capabilities["protocolVersion"]!.GetValue<string>()).Should().BeGreaterThanOrEqualTo(new Version(1, 1));
        capabilities["isolation"]?.GetValue<string>().Should().BeOneOf("shared-kernel", "user-space-kernel", "virtual-machine");
        capabilities["languages"]!.AsArray().Select(l => l!.GetValue<string>()).Should().Contain(Programs.Language);
        var limits = capabilities["limits"]!.AsObject();
        foreach (var name in new[] { "timeoutMs", "memoryBytes", "cpuTimeMs", "processes", "diskBytes", "outputBytes", "fileBytes" })
        {
            limits[name]!.GetValue<double>().Should().BeGreaterThan(0, $"the executor names the most it grants for {name}");
        }
    }

    /// <summary>Each answer of 1.1 names the level and the image of the sandbox that ran, and the limits applied.</summary>
    [Fact]
    public async Task Each_answer_reports_the_level_the_image_and_the_limits_applied()
    {
        _ = await CapabilitiesAsync() ?? Skip<JsonObject>("the executor speaks protocol 1.0");
        var (_, body) = await SendAsync(HttpMethod.Post, "execute", Execute(Programs.PrintHello));
        body!["isolation"]!.GetValue<string>().Should().BeOneOf("shared-kernel", "user-space-kernel", "virtual-machine");
        body["imageDigest"]!.GetValue<string>().Should().StartWith("sha256:");
        body["limitsApplied"]!["timeoutMs"]!.GetValue<double>().Should().BeGreaterThan(0);
        body["outputFiles"].Should().NotBeNull();
        body["outputTruncated"]!.GetValue<bool>().Should().BeFalse();
    }

    /// <summary>A stream is cut at the output limit asked for, and the answer says so.</summary>
    [Fact]
    public async Task Output_is_cut_at_the_output_limit()
    {
        _ = await CapabilitiesAsync() ?? Skip<JsonObject>("the executor speaks protocol 1.0, which has no output limit");
        var message = Execute(Programs.Flood);
        message["limits"] = new JsonObject { ["outputBytes"] = 1024 };
        var (_, body) = await SendAsync(HttpMethod.Post, "execute", message);
        body!["outputTruncated"]!.GetValue<bool>().Should().BeTrue();
        body["stdout"]!.GetValue<string>().Length.Should().BeLessThanOrEqualTo(1024);
        body["limitsReached"]!.AsArray().Select(l => l!.GetValue<string>()).Should().Contain("OutputBytes");
    }

    /// <summary>A limit above the executor's most is refused with 422 and the control named, before anything runs.</summary>
    [Fact]
    public async Task A_limit_above_the_executors_most_is_refused_with_the_control_named()
    {
        var capabilities = await CapabilitiesAsync() ?? Skip<JsonObject>("the executor speaks protocol 1.0");
        var most = capabilities["limits"]!["processes"]!.GetValue<long>();
        var message = Execute(Programs.PrintHello);
        message["limits"] = new JsonObject { ["processes"] = most + 1 };
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", message);
        status.Should().Be(HttpStatusCode.UnprocessableEntity);
        (body!["code"]!.GetValue<string>(), body["control"]!.GetValue<string>()).Should().Be(("control_unavailable", "limits.processes"));
    }

    /// <summary>A network list is refused with 422 by an executor that cannot enforce one.</summary>
    [Fact]
    public async Task A_network_list_is_refused_where_the_executor_cannot_enforce_one()
    {
        var capabilities = await CapabilitiesAsync() ?? Skip<JsonObject>("the executor speaks protocol 1.0");
        if (capabilities["network"]?["allowList"]?.GetValue<bool>() == true)
        {
            Skip("the executor enforces network lists");
        }

        var message = Execute(Programs.PrintHello);
        message["allowNetwork"] = true;
        message["network"] = new JsonObject { ["mode"] = "allowList", ["destinations"] = new JsonArray("example.org:443") };
        var (status, body) = await SendAsync(HttpMethod.Post, "execute", message);
        status.Should().Be(HttpStatusCode.UnprocessableEntity);
        body!["control"]!.GetValue<string>().Should().Be("network.allowList");
    }

    /// <summary>A session keeps its files between requests, and another session id does not see them.</summary>
    [Fact]
    public async Task A_session_keeps_its_files_and_another_session_does_not_see_them()
    {
        await RequireAsync("sessions");
        var (one, other) = (NewSessionId(), NewSessionId());
        (await SendAsync(HttpMethod.Post, "execute", Execute(Programs.WriteFile, session: one))).Status.Should().Be(HttpStatusCode.OK);
        var (_, listed) = await SendAsync(HttpMethod.Get, $"sessions/{one}/files");
        listed!["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).Should().Contain("out.txt");
        (await SendAsync(HttpMethod.Post, "sessions/" + other, Open())).Status.Should().Be(HttpStatusCode.OK);
        var (_, apart) = await SendAsync(HttpMethod.Get, $"sessions/{other}/files");
        apart!["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).Should().NotContain("out.txt");
        await SendAsync(HttpMethod.Delete, $"sessions/{one}");
        await SendAsync(HttpMethod.Delete, $"sessions/{other}");
    }

    /// <summary>Opening a session says whether its sandbox is new; ending it destroys the sandbox with its files.</summary>
    [Fact]
    public async Task Opening_says_whether_the_sandbox_is_new_and_ending_destroys_it()
    {
        await RequireAsync("sessions");
        var id = NewSessionId();
        var (status, first) = await SendAsync(HttpMethod.Post, "sessions/" + id, Open());
        status.Should().Be(HttpStatusCode.OK);
        first!["isNew"]!.GetValue<bool>().Should().BeTrue();
        first["isolation"]!.GetValue<string>().Should().BeOneOf("shared-kernel", "user-space-kernel", "virtual-machine");
        (await SendAsync(HttpMethod.Post, "execute", Execute(Programs.WriteFile, session: id))).Status.Should().Be(HttpStatusCode.OK);
        var (_, again) = await SendAsync(HttpMethod.Post, "sessions/" + id, Open());
        again!["isNew"]!.GetValue<bool>().Should().BeFalse();

        var (ended, body) = await SendAsync(HttpMethod.Delete, "sessions/" + id);
        ended.Should().Be(HttpStatusCode.OK);
        body!["ended"]!.GetValue<bool>().Should().BeTrue();
        (await SendAsync(HttpMethod.Get, $"sessions/{id}/files")).Status.Should().Be(HttpStatusCode.NotFound, "an ended session is not open");
        var (_, reopened) = await SendAsync(HttpMethod.Post, "sessions/" + id, Open());
        reopened!["isNew"]!.GetValue<bool>().Should().BeTrue();
        var (_, empty) = await SendAsync(HttpMethod.Get, $"sessions/{id}/files");
        empty!["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).Should().NotContain("out.txt", "the files went with the sandbox");
        await SendAsync(HttpMethod.Delete, "sessions/" + id);
    }

    /// <summary>A file put in a session is read by its program and read back; a name that leaves the work folder is refused with 400, a file not
    /// there is answered 404, and a session not open is answered 404.</summary>
    [Fact]
    public async Task The_file_routes_put_list_and_get_and_refuse_a_path_that_leaves_the_work_folder()
    {
        await RequireAsync("fileStreams");
        var id = NewSessionId();
        (await SendAsync(HttpMethod.Get, $"sessions/{id}/files")).Status.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "sessions/" + id, Open())).Status.Should().Be(HttpStatusCode.OK);
        (await PutAsync(id, "in.txt", "streamed")).Should().Be(HttpStatusCode.NoContent);
        var (_, read) = await SendAsync(HttpMethod.Post, "execute", Execute(Programs.ReadFile, session: id));
        read!["stdout"]!.GetValue<string>().Should().Contain("streamed");

        using (var request = Request(HttpMethod.Get, $"sessions/{id}/files/in.txt"))
        using (var response = await Fixture.Client.SendAsync(request, Ct))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync(Ct)).Should().Be("streamed");
        }

        (await PutAsync(id, "..%2Fescape.txt", "x")).Should().Be(HttpStatusCode.BadRequest);
        (await PutAsync(id, "a/../../escape.txt", "x")).Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"sessions/{id}/files/absent.txt")).Status.Should().Be(HttpStatusCode.NotFound);
        await SendAsync(HttpMethod.Delete, "sessions/" + id);
    }

    /// <summary>An executor of 1.1 names the version of its answers.</summary>
    [Fact]
    public async Task Answers_name_the_protocol_version()
    {
        _ = await CapabilitiesAsync() ?? Skip<JsonObject>("the executor speaks protocol 1.0");
        using var request = Request(HttpMethod.Get, "health");
        using var response = await Fixture.Client.SendAsync(request, Ct);
        response.Headers.TryGetValues("Prism-Sandbox-Protocol", out var versions).Should().BeTrue();
        Version.Parse(versions!.Single()).Should().BeGreaterThanOrEqualTo(new Version(1, 1));
    }

    /// <summary>Marks the case as skipped, with the reason.</summary>
    /// <param name="reason">Why.</param>
    protected static void Skip(string reason) => throw new InvalidOperationException(DynamicSkip + reason);

    private static T Skip<T>(string reason) => throw new InvalidOperationException(DynamicSkip + reason);

    private static string NewSessionId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    private JsonObject Execute(string code, string? session = null)
    {
        var message = new JsonObject
        {
            ["language"] = Programs.Language,
            ["code"] = code,
            ["inputs"] = new JsonObject(),
            ["files"] = new JsonArray(),
            ["timeoutMs"] = 30_000,
            ["allowNetwork"] = false,
        };
        if (session is not null)
        {
            message["session"] = new JsonObject { ["id"] = session, ["idleSeconds"] = 120 };
        }

        return message;
    }

    private JsonObject Open() => new() { ["language"] = Programs.Language, ["timeoutMs"] = 30_000, ["idleSeconds"] = 120 };

    private HttpRequestMessage Request(HttpMethod method, string path, string? token = null, bool withToken = true)
    {
        var request = new HttpRequestMessage(method, new Uri(Fixture.Address, path));
        request.Headers.Add("Prism-Sandbox-Protocol", "1.1");
        if (withToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? Fixture.Token);
        }

        return request;
    }

    private async Task<(HttpStatusCode Status, JsonObject? Body)> SendAsync(HttpMethod method, string path, JsonObject? body = null, string? token = null, bool withToken = true)
    {
        using var request = Request(method, path, token, withToken);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await Fixture.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        JsonObject? json = null;
        if (text.Length > 0)
        {
            try
            {
                json = JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
            }
        }

        return (response.StatusCode, json);
    }

    private async Task<HttpStatusCode> PutAsync(string session, string escapedName, string content)
    {
        using var request = Request(HttpMethod.Put, $"sessions/{session}/files/{escapedName}");
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        using var response = await Fixture.Client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    private async Task<JsonObject?> CapabilitiesAsync()
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "capabilities");
        return status == HttpStatusCode.NotFound ? null : body;
    }

    private async Task<bool> ClaimsAsync(string capability) => (await CapabilitiesAsync())?[capability]?.GetValue<bool>() == true;

    private async Task RequireAsync(string capability)
    {
        if (!await ClaimsAsync(capability))
        {
            Skip($"the executor does not claim '{capability}'");
        }
    }
}
