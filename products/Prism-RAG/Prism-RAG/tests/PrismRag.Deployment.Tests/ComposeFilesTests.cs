using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// <c>ComposeFilesTests</c> (WP-9.7; implementation document 13, sections 8 and 9): every Compose file of
/// <c>deploy/compose</c>, in every file and profile combination, is valid for <c>docker compose config</c>, gives the
/// Prism-RAG containers only keys the hosts read (the options catalogue), has no default credentials, and keeps the
/// security rules of section 8, so that a later edit cannot weaken them unnoticed.
/// </summary>
public sealed partial class ComposeFilesTests
{
    /// <summary>
    /// The services without a health check, and why (document 13, section 8, rule 7): the observability profile's
    /// collector and dashboard are the vendors' images, which have no shell or client to check with, and nothing waits on
    /// them; the hosts send telemetry without waiting for it.
    /// </summary>
    private static readonly Dictionary<string, string> _withoutHealthCheck = new(StringComparer.Ordinal)
    {
        ["otel-collector"] = "the collector's image has no program a check could run",
        ["dashboard"] = "the dashboard's image has no program a check could run",
    };

    // A name that holds a credential, unless it names its file or is an identifier.
    private static readonly Regex _credential = CredentialName();

    public static TheoryData<string> Configurations => ComposeConfiguration.Names;

    public static TheoryData<string> Folders => ["dev", "minimal", "standard"];

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Docker_compose_config__succeeds(string name)
    {
        SkipWithoutDocker();

        var (exitCode, output) = await Compose.ConfigAsync(ComposeConfiguration.Named(name));

        exitCode.Should().Be(0, output);
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Every_variable_a_Prism_RAG_container_is_given__is_a_key_the_hosts_read(string name)
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));

        var unknown = PrismRagServices(resolved)
            .SelectMany(service => Environment(service.Value).Select(variable => $"{service.Name}: {variable.Name}"))
            .Where(entry => OptionsCatalogue.Current.Find(entry[(entry.IndexOf(": ", StringComparison.Ordinal) + 2)..]) is null)
            .ToArray();

        unknown.Should().BeEmpty("every setting of a Prism-RAG container must be a key a host reads (the options catalogue)");
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public void Every_variable_the_files_interpolate__is_documented_in_the_env_example(string folder)
    {
        var documented = Compose.Example(folder);

        var undocumented = Compose.Files(folder)
            .SelectMany(file => Compose.Interpolations(Compose.Text(folder, file)).Select(variable => (file, variable.Name)))
            .Where(entry => !documented.ContainsKey(entry.Name) && entry.Name != "COMPOSE_PROFILES")
            .Select(entry => $"{entry.file}: {entry.Name}")
            .Distinct()
            .ToArray();

        undocumented.Should().BeEmpty($"deploy/compose/{folder}/.env.example documents every variable");
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public void No_credential_has_a_default__in_the_files_or_the_env_example(string folder)
    {
        var defaults = Compose.Files(folder)
            .SelectMany(file => Compose.Interpolations(Compose.Text(folder, file)).Select(variable => (file, variable)))
            .Where(entry => _credential.IsMatch(entry.variable.Name) && !string.IsNullOrEmpty(entry.variable.Default))
            .Select(entry => $"{entry.file}: {entry.variable.Name} defaults to a value")
            .ToArray();
        var examples = Compose.Example(folder)
            .Where(entry => _credential.IsMatch(entry.Key) && entry.Value.Length > 0)
            .Select(entry => $".env.example: {entry.Key} has a value")
            .ToArray();

        defaults.Should().BeEmpty("a credential has no default (document 13, section 8, rule 1)");
        examples.Should().BeEmpty("a credential is never written in an example");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Secrets_are_files__never_values_in_the_environment(string name)
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));

        var values = Services(resolved)
            .SelectMany(service => Environment(service.Value).Select(variable => (Service: service.Name, Variable: variable.Name, variable.Value)))
            .Where(entry => _credential.IsMatch(Last(entry.Variable)) && entry.Value.Length > 0 && !Compose.OperatorValues.Values.Contains(entry.Value))
            .Select(entry => $"{entry.Service}: {entry.Variable}")
            .ToArray();
        var secrets = resolved.TryGetProperty("secrets", out var declared)
            ? declared.EnumerateObject().Where(secret => !secret.Value.TryGetProperty("file", out _)).Select(secret => secret.Name).ToArray()
            : [];

        values.Should().BeEmpty("a secret is mounted as a file and read through a …File setting (rule 2)");
        secrets.Should().BeEmpty("every Compose secret is a file of deploy/compose/secrets");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Every_Prism_RAG_host__is_given_the_key_encryption_key__which_both_key_rings_need(string name)
    {
        // Production refuses to start a host whose key rings (the secret store's and the hosts' own, D-R1-01) would be stored
        // unencrypted, so every API and worker container reads the key's file.
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));

        var hosts = PrismRagServices(resolved)
            .Where(service => !IsOneOff(service.Value) && service.Value.GetProperty("image").GetString() is { } image && (image.Contains("/api:", StringComparison.Ordinal) || image.Contains("/worker:", StringComparison.Ordinal)))
            .ToArray();
        var without = hosts
            .Where(service => !Environment(service.Value).Contains(("Prism__Rag__Security__KeyEncryptionKeyFile", "/run/secrets/key_encryption_key"))
                || !service.Value.TryGetProperty("secrets", out var secrets)
                || !secrets.EnumerateArray().Any(secret => (secret.ValueKind == JsonValueKind.String ? secret.GetString() : secret.GetProperty("source").GetString()) == "key_encryption_key"))
            .Select(service => service.Name)
            .ToArray();

        // The dev profile runs only the dependencies; the hosts run from the IDE.
        if (ComposeConfiguration.Named(name).Folder != "dev")
        {
            hosts.Should().NotBeEmpty("the profile runs the API");
        }

        without.Should().BeEmpty("every API and worker container is given the key-encryption key's file");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Every_long_running_service__has_a_health_check(string name)
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));

        var unchecked_ = Services(resolved)
            .Where(service => !IsOneOff(service.Value) && !_withoutHealthCheck.ContainsKey(service.Name))
            .Where(service => !service.Value.TryGetProperty("healthcheck", out var check)
                || !check.TryGetProperty("test", out var test)
                || (check.TryGetProperty("disable", out var disabled) && disabled.GetBoolean())
                || test.EnumerateArray().FirstOrDefault().GetString() == "NONE")
            .Select(service => service.Name)
            .ToArray();

        unchecked_.Should().BeEmpty("every long-running service has a health check (rule 7)");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Prism_RAG_services__wait_for_what_they_need_with_a_condition(string name)
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));

        var started = PrismRagServices(resolved)
            .Where(service => service.Value.TryGetProperty("depends_on", out _))
            .SelectMany(service => service.Value.GetProperty("depends_on").EnumerateObject()
                .Where(dependency => dependency.Value.GetProperty("condition").GetString() is not ("service_healthy" or "service_completed_successfully"))
                .Select(dependency => $"{service.Name} on {dependency.Name}"))
            .ToArray();

        started.Should().BeEmpty("an application service waits until what it needs is healthy or done (rule 7)");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Prism_RAG_containers__have_a_read_only_root__no_capabilities__and_no_new_privileges(string name)
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));

        var weak = PrismRagServices(resolved)
            .Where(service => !(service.Value.TryGetProperty("read_only", out var readOnly) && readOnly.GetBoolean())
                || !Strings(service.Value, "cap_drop").Contains("ALL")
                || !Strings(service.Value, "security_opt").Contains("no-new-privileges:true")
                || Strings(service.Value, "cap_add").Count > 0
                || (service.Value.TryGetProperty("privileged", out var privileged) && privileged.GetBoolean()))
            .Select(service => service.Name)
            .ToArray();

        weak.Should().BeEmpty("Prism-RAG containers run with a read-only root filesystem, all capabilities dropped and no-new-privileges (rule 3)");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Only_the_API_or_the_proxy_publishes_a_port__and_anything_else_only_on_this_machine(string name)
    {
        SkipWithoutDocker();
        var configuration = ComposeConfiguration.Named(name);
        var resolved = await Compose.ResolvedAsync(configuration);
        string[] facing = configuration.Folder == "dev" ? [] : ["prismrag", "api", "proxy"];

        var exposed = Services(resolved)
            .Where(service => !facing.Contains(service.Name) && service.Value.TryGetProperty("ports", out _))
            .SelectMany(service => service.Value.GetProperty("ports").EnumerateArray()
                .Where(port => !port.TryGetProperty("host_ip", out var host) || host.GetString() != "127.0.0.1")
                .Select(port => $"{service.Name}: {port}"))
            .ToArray();

        exposed.Should().BeEmpty("databases, stores, brokers, the sandbox and administrative UIs are not published beyond this machine (rules 4 and 8)");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task The_sandbox_has_no_route_out__and_no_container_mounts_the_Docker_socket(string name)
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named(name));
        var networks = resolved.TryGetProperty("networks", out var declared) ? declared : default;

        var sockets = Services(resolved)
            .Where(service => service.Value.TryGetProperty("volumes", out var volumes) && volumes.EnumerateArray().Any(volume => volume.TryGetProperty("source", out var source) && source.GetString()!.Contains("docker.sock", StringComparison.Ordinal)))
            .Select(service => service.Name)
            .ToArray();
        var routed = Services(resolved)
            .Where(service => service.Name == "sandbox-executor")
            .SelectMany(service => service.Value.GetProperty("networks").EnumerateObject().Select(network => network.Name))
            .Where(network => !(networks.GetProperty(network).TryGetProperty("internal", out var isInternal) && isInternal.GetBoolean()))
            .ToArray();

        sockets.Should().BeEmpty("the Docker socket is never mounted into a container (rule 5)");
        routed.Should().BeEmpty("the sandbox executor joins internal networks only (rule 5)");
    }

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task Prism_RAG_images_take_the_release_version__and_third_party_images_are_pinned(string name)
    {
        SkipWithoutDocker();
        var configuration = ComposeConfiguration.Named(name);
        var resolved = await Compose.ResolvedAsync(configuration);
        var version = Compose.Example(configuration.Folder).GetValueOrDefault("PRISM_RAG_VERSION");

        var images = Services(resolved).Select(service => (service.Name, Image: service.Value.GetProperty("image").GetString()!)).ToArray();
        var ours = images.Where(image => image.Image.StartsWith("prismrag/", StringComparison.Ordinal)).ToArray();
        var floating = images
            .Where(image => !image.Image.StartsWith("prismrag/", StringComparison.Ordinal))
            .Where(image => PinnedTag().Match(image.Image) is not { Success: true } match || match.Groups["tag"].Value == "latest" || !match.Groups["tag"].Value.Any(char.IsDigit))
            .Select(image => $"{image.Name}: {image.Image}")
            .ToArray();

        ours.Should().OnlyContain(image => image.Image.EndsWith($":{version}", StringComparison.Ordinal), "every Prism-RAG image is the release's (PRISM_RAG_VERSION)");
        floating.Should().BeEmpty("a third-party image is pinned by a version tag, and by digest for a release (rule 6)");
    }

    [Fact]
    public void Third_party_images__are_settings_of_the_env_example_with_the_files_own_default()
    {
        var problems = new List<string>();
        foreach (var folder in new[] { "dev", "minimal", "standard" })
        {
            var example = Compose.Example(folder);
            foreach (var file in Compose.Files(folder))
            {
                foreach (Match image in ImageLine().Matches(Compose.Text(folder, file)))
                {
                    var value = image.Groups["value"].Value;
                    if (value.Contains("PRISM_RAG_IMAGE_PREFIX", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var setting = Compose.Interpolations(value).FirstOrDefault();
                    if (setting.Name is null || !setting.Name.EndsWith("_IMAGE", StringComparison.Ordinal) || setting.Default is null)
                    {
                        problems.Add($"{folder}/{file}: {value} is not ${{<NAME>_IMAGE:-<image>:<tag>}}");
                    }
                    else if (example.GetValueOrDefault(setting.Name) != setting.Default)
                    {
                        problems.Add($"{folder}/{file}: {setting.Name} is {setting.Default} in the file and {example.GetValueOrDefault(setting.Name) ?? "missing"} in .env.example");
                    }
                }
            }
        }

        problems.Should().BeEmpty("a third-party image is pinned in .env (document 13, section 2)");
    }

    [Fact]
    public async Task The_air_gapped_overlay__leaves_a_route_out_to_the_proxy_alone__and_installs_the_layout_pack_from_the_bundle()
    {
        SkipWithoutDocker();
        var resolved = await Compose.ResolvedAsync(ComposeConfiguration.Named("standard air-gapped with every profile"));
        var networks = resolved.GetProperty("networks");

        var routed = Services(resolved)
            .Where(service => service.Value.TryGetProperty("networks", out _))
            .Where(service => service.Value.GetProperty("networks").EnumerateObject().Any(network => !(networks.GetProperty(network.Name).TryGetProperty("internal", out var isInternal) && isInternal.GetBoolean())))
            .Select(service => service.Name)
            .ToArray();
        var modelPack = resolved.GetProperty("services").GetProperty("model-pack");

        routed.Should().Equal(["proxy"], "only the proxy, which users reach, is on a network with a route out");
        modelPack.GetProperty("network_mode").GetString().Should().Be("none");
        Strings(modelPack, "command").Should().ContainInConsecutiveOrder("--bundle", "/bundle");
    }

    private static void SkipWithoutDocker() => Assert.SkipUnless(Compose.DockerAvailable, "docker compose is not available on this machine.");

    private static IEnumerable<(string Name, JsonElement Value)> Services(JsonElement resolved) =>
        resolved.GetProperty("services").EnumerateObject().Select(service => (service.Name, service.Value));

    private static IEnumerable<(string Name, JsonElement Value)> PrismRagServices(JsonElement resolved) =>
        Services(resolved).Where(service => service.Value.GetProperty("image").GetString()!.StartsWith("prismrag/", StringComparison.Ordinal));

    private static IEnumerable<(string Name, string Value)> Environment(JsonElement service) =>
        service.TryGetProperty("environment", out var environment)
            ? environment.EnumerateObject().Select(variable => (variable.Name, variable.Value.ValueKind == JsonValueKind.Null ? string.Empty : variable.Value.GetString() ?? string.Empty))
            : [];

    private static List<string> Strings(JsonElement service, string property) =>
        service.TryGetProperty(property, out var values) && values.ValueKind == JsonValueKind.Array ? [.. values.EnumerateArray().Select(value => value.GetString()!)] : [];

    // A service that runs to completion: restart "no" and no health check needed (the migrator, the volumes' owner, the model pack).
    private static bool IsOneOff(JsonElement service) => service.TryGetProperty("restart", out var restart) && restart.GetString() == "no";

    private static string Last(string variable) => variable.Split("__")[^1];

    [GeneratedRegex(@"(PASSWORD|SECRET|TOKEN|APIKEY|API_KEY|PRIVATE_KEY|ENCRYPTION_KEY|CREDENTIAL)(?!_?ID$)(?!.*(FILE|File|_ID|Id)$)", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialName();

    [GeneratedRegex(@"^(?<repository>[^@]+?):(?<tag>[^:@/]+)(@sha256:[0-9a-f]{64})?$")]
    private static partial Regex PinnedTag();

    [GeneratedRegex(@"^\s*image:\s*(?<value>\S+)", RegexOptions.Multiline)]
    private static partial Regex ImageLine();
}
