using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// The Compose files of <c>deploy/compose</c> read as written, without Docker (C7.3; L11, section 7): each parses, gives
/// the Prism-RAG containers only keys the hosts read, names the images of the release, keeps them hardened, and holds
/// the services and profiles of its profile. <see cref="ComposeFilesTests"/> checks the files as <c>docker compose
/// config</c> resolves them, on a machine with Docker; these run everywhere.
/// </summary>
public sealed partial class ComposeFilesAsWrittenTests
{
    public static TheoryData<string, string> Files =>
        [.. new[] { "dev", "minimal", "standard" }.SelectMany(folder => Compose.Files(folder).Select(file => (folder, file)))];

    public static TheoryData<string> Profiles => ["minimal", "standard"];

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_file__parses__without_a_repeated_key(string folder, string file)
    {
        // As written, before its anchors are merged: Compose refuses a repeated key, which a lenient reader would keep last.
        using var reader = new StringReader(ComposeTag().Replace(Compose.Text(folder, file), string.Empty));

        var parse = () => new DeserializerBuilder().WithDuplicateKeyChecking().Build().Deserialize<Dictionary<object, object?>>(reader);

        parse.Should().NotThrow();
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_setting_a_Prism_RAG_service_is_given__is_a_key_the_hosts_read(string folder, string file)
    {
        var unknown = Services(folder, file)
            .Where(service => DeploymentImages.IsPrismRag(Text(service.Value, "image")))
            .SelectMany(service => Environment(service.Value).Select(variable => $"{service.Name}: {variable}"))
            .Where(entry => !DeploymentKeys.IsKnown(entry[(entry.IndexOf(": ", StringComparison.Ordinal) + 2)..]))
            .ToArray();

        unknown.Should().BeEmpty("every setting of a Prism-RAG container is a key a host reads: the options catalogue, or Prism Gateway's options");
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void Every_setting_of_the_models_file__is_a_key_the_hosts_read(string folder)
    {
        var settings = ModelsSetting().Matches(Compose.Text(folder, "models.env.example")).Select(match => match.Groups["name"].Value).ToArray();

        settings.Should().NotBeEmpty();
        settings.Where(setting => !DeploymentKeys.IsKnown(setting)).Should().BeEmpty("models.env.example names keys of Prism Gateway and Prism-RAG");
        settings.Should().Contain(["Prism__Gateway__Connections__main__Provider", "Prism__Gateway__Connections__main__Endpoint", "Prism__Gateway__Defaults__Chat", "Prism__Gateway__Defaults__Embedding"]);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void The_application_services__read_the_models_file_if_it_is_there(string folder)
    {
        var hosts = Services(folder, "compose.yaml").Where(service => DeploymentImages.NameOf(Text(service.Value, "image") ?? string.Empty) is DeploymentImages.Api or DeploymentImages.Parser).ToArray();

        hosts.Should().NotBeEmpty();
        foreach (var (name, service) in hosts)
        {
            var files = Node.List(service, "env_file").Select(entry => (Path: Node.Text(entry, "path"), Required: Node.Text(entry, "required"))).ToArray();
            files.Should().ContainSingle(entry => entry.Path == "./models.env" && entry.Required == "false", $"{name} reads models.env, which an operator may leave out");
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Prism_RAG_images__are_the_releases__under_the_published_images_prefix(string folder, string file)
    {
        var images = Services(folder, file).Select(service => Text(service.Value, "image")).OfType<string>().Where(DeploymentImages.IsPrismRag).ToArray();

        images.Should().OnlyContain(image => image == $"${{PRISM_RAG_IMAGE_PREFIX:-{DeploymentImages.Prefix}}}/{DeploymentImages.NameOf(image)}:${{PRISM_RAG_VERSION:?set PRISM_RAG_VERSION}}", "an image is ${PRISM_RAG_IMAGE_PREFIX:-…}/<name>:${PRISM_RAG_VERSION}");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Prism_RAG_services__run_read_only__without_capabilities__and_without_new_privileges(string folder, string file)
    {
        var weak = Services(folder, file)
            .Where(service => DeploymentImages.IsPrismRag(Text(service.Value, "image")))
            .Where(service => Text(service.Value, "read_only") != "true"
                || !Node.List(service.Value, "cap_drop").Contains("ALL")
                || !Node.List(service.Value, "security_opt").Contains("no-new-privileges:true")
                || Node.List(service.Value, "cap_add").Count > 0)
            .Select(service => service.Name)
            .ToArray();

        weak.Should().BeEmpty("Prism-RAG containers run with a read-only root, all capabilities dropped and no-new-privileges (rule 3)");
    }

    [Fact]
    public void The_Minimal_profile__is_one_application_service_with_every_role__PostgreSQL_with_pgvector__and_a_migrator_run()
    {
        var services = Services("minimal", "compose.yaml").ToDictionary(service => service.Name, service => service.Value);
        var applications = services.Where(service => DeploymentImages.NameOf(Text(service.Value, "image") ?? string.Empty) is DeploymentImages.Api or DeploymentImages.Parser).ToArray();
        var migrators = services.Where(service => DeploymentImages.NameOf(Text(service.Value, "image") ?? string.Empty) == DeploymentImages.Migrator).ToArray();

        applications.Should().ContainSingle("the Minimal profile runs one application container");
        var (name, application) = applications[0];
        DeploymentImages.NameOf(Text(application, "image")!).Should().Be(DeploymentImages.Api);
        Environment(application, values: true).Should().Contain("Prism__Rag__Host__Roles=all");
        migrators.Should().ContainSingle();
        Text(migrators[0].Value, "restart").Should().Be("no", "the migrator runs to completion");
        Text(services["postgres"], "image").Should().Contain("pgvector");
        Text(Node.Path(application, "depends_on", migrators[0].Key), "condition").Should().Be("service_completed_successfully", $"{name} starts after the migration");
        services.Keys.Should().BeEquivalentTo(["postgres", "volumes-init", "migrator", name], "PostgreSQL, the volumes' owner, the migrator and the application: no web client, no sandbox, no parser container");
    }

    [Fact]
    public void The_Standard_profile__has_an_API__a_worker__and_exactly_its_optional_profiles()
    {
        var services = Services("standard", "compose.yaml").ToDictionary(service => service.Name, service => service.Value);
        var profiles = services.Values.SelectMany(service => Node.List(service, "profiles")).Select(profile => profile!.ToString()!).Distinct().ToArray();

        DeploymentImages.NameOf(Text(services["api"], "image")!).Should().Be(DeploymentImages.Api);
        Environment(services["api"], values: true).Should().Contain("Prism__Rag__Host__Roles=api");
        DeploymentImages.NameOf(Text(services["worker"], "image")!).Should().Be(DeploymentImages.Parser);
        Environment(services["worker"], values: true).Should().Contain(variable => variable.StartsWith("Prism__Rag__Host__Roles=", StringComparison.Ordinal) && variable.Contains("ingestion", StringComparison.Ordinal));
        profiles.Should().BeEquivalentTo(ComposeConfiguration.StandardProfiles, "the profiles of L11, section 7: layout, qdrant, s3, valkey, nats, observability");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void No_file_runs_a_mail_catcher__a_sandbox__or_a_local_model_server(string folder, string file)
    {
        // Nothing sends mail any more (Prism-RAG keeps no accounts); the sandbox left with the agents; the models are
        // Prism Gateway's connections (C7.3).
        var gone = Services(folder, file)
            .Where(service => GoneService().IsMatch(service.Name) || GoneService().IsMatch(Text(service.Value, "image") ?? string.Empty))
            .Select(service => service.Name)
            .ToArray();

        gone.Should().BeEmpty();
    }

    [Fact]
    public void The_deployment_assets__use_the_suites_roots__and_the_database_roles_of_the_baseline()
    {
        // Settings under Prism:Rag: and Prism:Gateway: (Prism__Rag__…, Prism__Gateway__…), never the old root; the roles
        // prism_rag_owner and prism_rag_app, never the platform's (C0.7, C6.1).
        var root = Path.Combine(Repository.SolutionRoot, "deploy");
        var stale = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .SelectMany(path => File.ReadAllLines(path).Select((line, index) => (Path: Path.GetRelativePath(root, path).Replace('\\', '/'), Line: index + 1, Text: line)))
            .Where(line => StaleName().IsMatch(line.Text))
            .Select(line => $"{line.Path}:{line.Line}: {line.Text.Trim()}")
            .ToArray();

        stale.Should().BeEmpty();
    }

    private static IEnumerable<(string Name, Dictionary<object, object?> Value)> Services(string folder, string file) =>
        ((Dictionary<object, object?>?)Node.Path(Load(folder, file), "services") ?? [])
            .Select(service => (service.Key.ToString()!, service.Value as Dictionary<object, object?> ?? []));

    // The file as nested dictionaries and lists, with its anchors merged. Compose's own tags (!override, !reset) are dropped:
    // they say how an overlay replaces what it lays over, not what it holds.
    private static Dictionary<object, object?> Load(string folder, string file)
    {
        var text = ComposeTag().Replace(Compose.Text(folder, file), string.Empty);
        using var reader = new StringReader(text);
        return new DeserializerBuilder().Build().Deserialize<Dictionary<object, object?>>(new MergingParser(new Parser(reader))) ?? [];
    }

    private static string? Text(object? node, params string[] keys) => Node.Text(node, keys);

    // The names of a service's variables, from a mapping or a list of NAME=value; with the values when asked.
    private static IEnumerable<string> Environment(Dictionary<object, object?> service, bool values = false) =>
        Node.Path(service, "environment") switch
        {
            Dictionary<object, object?> map => map.Select(pair => values ? $"{pair.Key}={pair.Value}" : pair.Key.ToString()!),
            List<object?> list => list.Select(entry => entry!.ToString()!).Select(entry => values ? entry : entry.Split('=')[0]),
            _ => [],
        };

    [GeneratedRegex(@"^[ \t]*#?[ \t]*(?<name>Prism__[A-Za-z0-9_.\-]+)=", RegexOptions.Multiline)]
    private static partial Regex ModelsSetting();

    [GeneratedRegex(@"!(override|reset)\b")]
    private static partial Regex ComposeTag();

    [GeneratedRegex(@"mailpit|\bmail\b|sandbox|ollama", RegexOptions.IgnoreCase)]
    private static partial Regex GoneService();

    [GeneratedRegex(@"\bPrismRag__|\bPRISMRAG_[A-Z]|\bprismrag_(app|owner)\b|\bprismrag/(api|worker|migrator|cli)\b")]
    private static partial Regex StaleName();
}
