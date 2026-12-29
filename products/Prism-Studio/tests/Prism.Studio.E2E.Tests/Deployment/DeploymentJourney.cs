using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>The milestone journey of <see cref="HandPublishedAgentTests"/> against a deployed profile (T12.4): a plan published with the migrator image's
/// development command, a run started over the API with an app key, its tool call waiting for an approval, whatever the test does to the deployment
/// meanwhile, the approval decided through the inbox, and the run completed with the tool called once. A profile runs it in the environment
/// Development, through an overlay the test writes, whose development keys stand in for a person and an API key; the scripted model is on this
/// machine, reached by the containers at <c>host.docker.internal</c>.</summary>
internal static class DeploymentJourney
{
    public const string MemberKey = HandPublishedAgentTests.MemberKey, AppKey = HandPublishedAgentTests.AppKey;

    /// <summary>The settings the journey needs in each host service: the development keys, the model's connection and the outbound rule for an
    /// address on this machine.</summary>
    public static IReadOnlyDictionary<string, string> Settings(ScriptedModelServer model) => new Dictionary<string, string>
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Development",
        ["Prism__Studio__Http__Outbound__AllowPrivateNetworks"] = "true",
        ["Prism__Gateway__Connections__openai__Endpoint"] = new Uri(model.Address, "v1/").ToString(),
        ["Prism__Gateway__Connections__openai__Credential"] = "openai-test",
        ["Prism__Gateway__Connections__openai__AllowInsecureTransport"] = "true",
        ["Prism__Gateway__Secrets__openai-test"] = "sk-test-not-a-real-key",
        ["Prism__Gateway__Catalogue__openai/gpt-test__Kind"] = "Chat",
        ["Prism__Gateway__Catalogue__openai/gpt-test__Capabilities__0"] = "Streaming",
        ["Prism__Gateway__Catalogue__openai/gpt-test__Capabilities__1"] = "Tools",
        ["Prism__Gateway__Defaults__chat"] = "openai/gpt-test",
        ["Prism__Studio__Development__Keys__0__Key"] = MemberKey,
        ["Prism__Studio__Development__Keys__0__Workspace"] = "acme",
        ["Prism__Studio__Development__Keys__0__Subject"] = "user:0195f0a0-0000-7000-8000-0000000000aa",
        ["Prism__Studio__Development__Keys__0__Role"] = "Admin",
        ["Prism__Studio__Development__Keys__1__Key"] = AppKey,
        ["Prism__Studio__Development__Keys__1__Workspace"] = "acme",
        ["Prism__Studio__Development__Keys__1__Kind"] = "Key",
    };

    /// <summary>Writes an overlay that gives the services the journey's settings, and returns its path.</summary>
    public static string Overlay(string folder, ScriptedModelServer model, params string[] services)
    {
        var yaml = new StringBuilder("services:\n");
        foreach (var service in services)
        {
            yaml.Append("  ").Append(service).Append(":\n    extra_hosts: ['host.docker.internal:host-gateway']\n    environment:\n");
            foreach (var (key, value) in Settings(model))
            {
                yaml.Append("      ").Append(key).Append(": '").Append(value).Append("'\n");
            }
        }

        var path = Path.Combine(folder, "journey.yaml");
        File.WriteAllText(path, yaml.ToString());
        return path;
    }

    /// <summary>Publishes the journey's plan as the live version of the API app <paramref name="app"/>, with the migrator image's development command
    /// and the owner's connection its service holds.</summary>
    public static async Task PublishAsync(ComposeProject project, string plan, string app, CancellationToken ct, string service = "migrate")
    {
        var plans = Directory.CreateDirectory(Path.Combine(project.Scratch, "plans")).FullName;
        await File.WriteAllTextAsync(Path.Combine(plans, app + ".json"), plan, ct);
        var (exit, output) = await project.ComposeAsync(ct, "run", "--rm", "--no-deps", "-v", $"{plans.Replace('\\', '/')}:/plans:ro", service,
            "dev", "publish-plan", $"/plans/{app}.json", "--workspace", "acme", "--app", app);
        exit.Should().Be(0, output);
    }

    public static HttpClient Client(Uri address, string key)
    {
        var client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    /// <summary>Waits until acme is active: the development command creates it through the lifecycle, and the deployment's saga makes it active (T4.5).</summary>
    public static Task WaitForActiveAsync(Uri address, CancellationToken ct) => HandPublishedAgentTests.WaitForActiveAsync(address, MemberKey, "acme", ct);

    /// <summary>Starts a run of the app, returns its identifier once it waits for the approval; first waits until acme is active.</summary>
    public static async Task<string> StartWaitingRunAsync(Uri address, string app, CancellationToken ct)
    {
        await WaitForActiveAsync(address, ct);
        using var client = Client(address, AppKey);
        var started = await client.PostAsJsonAsync(new Uri($"/api/v1/workspaces/acme/apps/{app}/runs", UriKind.Relative),
            new { input = new { text = "Please cancel order A-1009." } }, ct);
        var body = JsonElement.Parse(await started.Content.ReadAsStringAsync(ct));
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, body.ToString());
        var run = body.GetProperty("run").GetProperty("id").GetString()!;
        (await WaitForRunAsync(address, AppKey, run, s => s == "waiting", ct)).Should().Be("waiting");
        return run;
    }

    /// <summary>Decides the run's approval through the inbox, and waits for the run to complete.</summary>
    public static async Task DecideAndCompleteAsync(Uri address, string run, CancellationToken ct)
    {
        using var member = Client(address, MemberKey);
        JsonElement item = default;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var inbox = await member.GetAsync(new Uri("/api/v1/workspaces/acme/inbox", UriKind.Relative), ct);
            if (inbox.IsSuccessStatusCode)
            {
                var items = JsonElement.Parse(await inbox.Content.ReadAsStringAsync(ct)).GetProperty("items").EnumerateArray().Where(i => i.GetProperty("runId").GetString() == run).ToList();
                if (items.Count == 1)
                {
                    item = items[0];
                    break;
                }
            }

            await Task.Delay(1000, ct);
        }

        item.ValueKind.Should().Be(JsonValueKind.Object, "the run's approval is in the inbox");
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue(item.ToString());
        var decided = await member.PostAsJsonAsync(new Uri($"/api/v1/workspaces/acme/inbox/{item.GetProperty("id").GetString()}/decision", UriKind.Relative),
            new { decision = "approve", comment = "As asked." }, ct);
        decided.StatusCode.Should().Be(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync(ct));
        (await WaitForRunAsync(address, MemberKey, run, s => s is "completed" or "failed", ct)).Should().Be("completed");
    }

    /// <summary>Polls the run until its status satisfies <paramref name="done"/> or two minutes pass; the last status read.</summary>
    public static async Task<string?> WaitForRunAsync(Uri address, string key, string run, Func<string, bool> done, CancellationToken ct)
    {
        using var client = Client(address, key);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        string? status = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var response = await client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), ct);
                if (response.IsSuccessStatusCode)
                {
                    status = JsonElement.Parse(await response.Content.ReadAsStringAsync(ct)).GetProperty("status").GetString();
                    if (status is not null && done(status))
                    {
                        return status;
                    }
                }
            }
            catch (HttpRequestException)
            {
                // An instance being replaced: the next poll reaches another.
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
            }

            await Task.Delay(1000, ct);
        }

        return status;
    }

    /// <summary>Waits until the address answers 200 at <paramref name="path"/>.</summary>
    public static async Task<HttpStatusCode?> WaitReadyAsync(Uri address, string path, CancellationToken ct) =>
        await HostProcess.PollAsync(address, path, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(5), () => false, ct);
}
