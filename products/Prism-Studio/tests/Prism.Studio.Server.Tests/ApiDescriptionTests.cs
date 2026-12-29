using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;

namespace Prism.Studio.Server.Tests;

/// <summary>T3.5: the committed OpenAPI description (<c>openapi/v1.json</c>) equals the one the server generates. With
/// <c>PRISM_STUDIO_UPDATE_OPENAPI=1</c> the test writes the generated description instead, for a change that means to alter the API.</summary>
public sealed class ApiDescriptionTests
{
    internal static string Committed()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "openapi", "v1.json");
    }

    internal static async Task<string> GeneratedAsync()
    {
        await using var app = ServerRig.Build("Host=localhost;Database=unused", ephemeralKeys: true);
        await app.StartAsync(TestContext.Current.CancellationToken);
        var text = await app.GetTestClient().GetStringAsync(StudioServer.DescriptionPath, TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);
        return JsonNode.Parse(text)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
    }

    [Fact]
    public async Task The_committed_description_equals_the_generated_one()
    {
        var generated = await GeneratedAsync();
        var path = Committed();
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, generated, TestContext.Current.CancellationToken);
        }

        File.Exists(path).Should().BeTrue("openapi/v1.json is committed; write it with PRISM_STUDIO_UPDATE_OPENAPI=1");
        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n").Should().Be(generated,
            "the API changed: review the difference, then write the description again with PRISM_STUDIO_UPDATE_OPENAPI=1");
    }

    [Fact]
    public async Task The_description_carries_the_run_and_inbox_routes_with_their_problems()
    {
        using var document = JsonDocument.Parse(await GeneratedAsync());
        var root = document.RootElement;
        root.GetProperty("openapi").GetString().Should().StartWith("3.1");
        var paths = root.GetProperty("paths");
        foreach (var route in new[]
                 {
                     "/api/v1/workspaces/{workspace}/apps/{app}/runs", "/api/v1/workspaces/{workspace}/runs/{run}", "/api/v1/workspaces/{workspace}/runs/{run}/events",
                     "/api/v1/workspaces/{workspace}/runs/{run}/cancel", "/api/v1/workspaces/{workspace}/runs/{run}/inputs/{requestId}",
                     "/api/v1/workspaces/{workspace}/inbox", "/api/v1/workspaces/{workspace}/inbox/{id}/decision",
                 })
        {
            paths.TryGetProperty(route, out _).Should().BeTrue(route);
        }

        paths.GetProperty("/api/v1/workspaces/{workspace}/apps/{app}/runs").GetProperty("post").GetProperty("responses").TryGetProperty("409", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Every_parameter_of_a_path_is_declared_on_each_of_its_operations()
    {
        // T13.1: the web client's types are generated from the description, and a workspace the middleware resolves is still a path parameter.
        using var document = JsonDocument.Parse(await GeneratedAsync());
        var missing = new List<string>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            var names = System.Text.RegularExpressions.Regex.Matches(path.Name, @"\{([^}]+)\}").Select(m => m.Groups[1].Value).ToList();
            foreach (var operation in path.Value.EnumerateObject().Where(o => o.Value.ValueKind == JsonValueKind.Object && o.Value.TryGetProperty("responses", out _)))
            {
                var declared = operation.Value.TryGetProperty("parameters", out var parameters)
                    ? parameters.EnumerateArray().Where(p => p.GetProperty("in").GetString() == "path").Select(p => p.GetProperty("name").GetString()).ToHashSet()
                    : [];
                missing.AddRange(names.Where(n => !declared.Contains(n)).Select(n => $"{operation.Name.ToUpperInvariant()} {path.Name}: {n}"));
            }
        }

        missing.Should().BeEmpty();
    }
}
