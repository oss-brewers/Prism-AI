namespace Prism.Studio.E2E.Tests.Deployment;

/// <summary>T12.4, L11, section 7.3: the Scale profile (deploy/scale) renders with Kustomize into each role its own deployment, every pod unprivileged
/// on a read-only file system with the role's readiness, the migrator as a job, and the scaling signals of L11: apps on open streams and request
/// rate, runtime on the age of the oldest pending workflow instance, design on CPU. It is rendered, not applied: the tier has no cluster.</summary>
[Trait("Category", "Deployment")]
public sealed class ScaleProfileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Roles = ["design", "apps", "runtime", "scheduler", "channels"];

    // A document of the kind: its own line, not a reference in a scaling target.
    private static bool Is(string document, string kind) =>
        System.Text.RegularExpressions.Regex.IsMatch(document, $"^kind: {kind}$", System.Text.RegularExpressions.RegexOptions.Multiline);

    [Fact]
    public async Task Each_role_is_a_hardened_deployment_with_its_readiness_and_its_scaling_signal()
    {
        var (exit, rendered) = await ComposeProject.RunAsync("kubectl", ["kustomize", Path.Combine(ComposeProject.ProductRoot, "deploy", "scale")], null, null, Ct);
        exit.Should().Be(0, rendered);
        var documents = rendered.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n---\n");

        foreach (var role in Roles)
        {
            var deployment = documents.Single(d => Is(d, "Deployment") && d.Contains($"name: prism-studio-{role}\n", StringComparison.Ordinal));
            deployment.Should().Contain("namespace: prism-studio")
                .And.Contain("runAsNonRoot: true").And.Contain("readOnlyRootFilesystem: true").And.Contain("allowPrivilegeEscalation: false")
                .And.Contain($"path: /health/ready/{role}").And.Contain("image: ghcr.io/oss-brewers/prism-studio:")
                .And.Contain($"value: {role}\n").And.Contain("maxUnavailable: 0");
            documents.Should().Contain(d => Is(d, "PodDisruptionBudget") && d.Contains($"name: prism-studio-{role}\n", StringComparison.Ordinal));
        }

        documents.Single(d => Is(d, "Job")).Should().Contain("prism-studio-migrator:").And.Contain("--management-login");
        documents.Single(d => Is(d, "HorizontalPodAutoscaler") && d.Contains("name: prism-studio-apps\n", StringComparison.Ordinal))
            .Should().Contain("prism_studio_streams_open").And.Contain("prism_studio_app_requests_per_second");
        documents.Single(d => Is(d, "HorizontalPodAutoscaler") && d.Contains("name: prism-studio-design\n", StringComparison.Ordinal))
            .Should().Contain("name: cpu");
        documents.Single(d => Is(d, "ScaledObject")).Should().Contain("prism_workflow.instances").And.Contain("name: prism-studio-runtime");

        // The planes of every role but runtime reach runtime over HTTP; runtime serves the components' APIs and holds the management login.
        documents.Single(d => Is(d, "ConfigMap") && d.Contains("name: prism-studio-planes\n", StringComparison.Ordinal)).Should().Contain("http://prism-studio-runtime:8080");
        documents.Single(d => Is(d, "Deployment") && d.Contains("name: prism-studio-runtime\n", StringComparison.Ordinal))
            .Should().Contain("Prism__Studio__Runtime__ServeComponentApis").And.Contain("ManagementConnectionString").And.NotContain("prism-studio-planes");
        rendered.Should().NotContain("Password=", "secrets are mounted files, never settings");
    }
}
