using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// Puts a resource of a workspace-owned kind into a workspace, for the isolation suite to look for from another one.
/// Each workspace-owned entity of the product has one, which <see cref="IsolationSuite.Unseeded"/> checks.
/// </summary>
internal interface IIsolationSeeder
{
    /// <summary>The workspace-owned entity the seeder makes.</summary>
    Type EntityType { get; }

    /// <summary>Makes one in the workspace, as its owner; returns a text of it that must never appear in another workspace's answers.</summary>
    Task<string> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace);
}

/// <summary>The rules of the isolation suite.</summary>
internal static class IsolationSuite
{
    /// <summary>The seeders there are. A module that adds a workspace-owned entity adds its seeder here.</summary>
    public static IReadOnlyList<IIsolationSeeder> Seeders { get; } = [];

    /// <summary>The product's assemblies: every PrismRag assembly beside the tests that is not a test, a fixture or the test kit.</summary>
    public static IReadOnlyList<Assembly> ProductAssemblies() =>
        [.. Directory.GetFiles(AppContext.BaseDirectory, "PrismRag.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal) && !name.StartsWith("PrismRag.Testing", StringComparison.Ordinal)
                && !name.StartsWith("PrismRag.Fixtures", StringComparison.Ordinal) && name != "PrismRag.Conformance")
            .Select(name => Assembly.Load(name!))];

    /// <summary>The workspace-owned entity types without a seeder: each one fails the suite.</summary>
    public static IReadOnlyList<string> Unseeded(IEnumerable<Assembly> assemblies, IEnumerable<IIsolationSeeder> seeders)
    {
        var seeded = seeders.Select(seeder => seeder.EntityType).ToHashSet();
        return
        [
            .. assemblies.SelectMany(Loadable)
                .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IWorkspaceOwned).IsAssignableFrom(type) && !seeded.Contains(type))
                .Select(type => $"{type.FullName} is owned by a workspace and has no isolation seeder.")
                .Order(StringComparer.Ordinal),
        ];
    }

    private static IEnumerable<Type> Loadable(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}

/// <summary>
/// The isolation suite (design document 07, threat T1): every route that names a workspace, called by a member of
/// workspace A with workspace B's ids, answers 404 or 403 and nothing of B.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class IsolationSuiteTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Routes_naming_a_workspace__called_with_another_workspaces_ids__answer_nothing_of_it()
    {
        var alice = await _host.SignUpAsync("alice");
        var bob = await _host.SignUpAsync("bob");
        var bobsMember = await _host.SignUpAsync("bobs-member");
        await SecurityHost.TeamAsync(alice, "Alpha");
        var secretName = $"Bravo-{IdFactory.System.NewGuid():N}";
        var bravo = await SecurityHost.TeamAsync(bob, secretName, (bobsMember, "editor"));
        var invitation = await SecurityHost.PendingInvitationAsync(bob, bravo);
        var secrets = new List<string> { secretName, bob.Email, bobsMember.Email };
        foreach (var seeder in IsolationSuite.Seeders)
        {
            secrets.Add(await seeder.SeedAsync(_host, bob, bravo));
        }

        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Pattern.Contains("{workspaceId", StringComparison.Ordinal)).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            foreach (var method in route.Methods)
            {
                var path = RouteValue().Replace(route.Pattern, match => match.Groups["name"].Value switch
                {
                    "workspaceId" => bravo.ToString(),
                    "userId" => bobsMember.User.ToString(),
                    "invitationId" => invitation.ToString(),
                    _ => "x",
                });
                using var response = await alice.SendAsync(new HttpMethod(method), path);
                var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
                {
                    failures.Add($"{method} {route.Pattern}: answered {(int)response.StatusCode}");
                }

                failures.AddRange(secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"{method} {route.Pattern}: the answer holds '{secret}'"));
            }
        }

        failures.Should().BeEmpty();
        (await SecurityHost.ReadAsync<List<Identity.Contracts.WorkspaceResponse>>(await bob.SendAsync(HttpMethod.Get, "/api/v1/workspaces"))).Should().Contain(workspace => workspace.Id == bravo, "the calls changed nothing of B");
    }

    [Fact]
    public void Every_workspace_owned_entity__has_an_isolation_seeder() =>
        IsolationSuite.Unseeded(IsolationSuite.ProductAssemblies(), IsolationSuite.Seeders).Should().BeEmpty();

    [Fact]
    public void Rule__finds_a_workspace_owned_entity_without_a_seeder()
    {
        var unseeded = IsolationSuite.Unseeded([typeof(IsolationSuiteTests).Assembly], IsolationSuite.Seeders);

        unseeded.Should().ContainSingle().Which.Should().Contain(nameof(Forgotten));
        IsolationSuite.ProductAssemblies().Select(assembly => assembly.GetName().Name).Should().Contain(["PrismRag.Identity", "PrismRag.Infrastructure"]).And.NotContain("PrismRag.Security.Tests");
    }

    /// <summary>A workspace-owned entity nobody seeds: the rule must find it.</summary>
    internal sealed class Forgotten : IWorkspaceOwned
    {
        public WorkspaceId WorkspaceId { get; init; }
    }

    [GeneratedRegex(@"\{(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}
