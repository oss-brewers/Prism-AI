using Npgsql;
using Prism.Studio.Kernel;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>What <c>POST /policy:preview</c> answers: how many live apps were checked, and each way the policy about to be saved would refuse what a
/// live version runs, by app.</summary>
public sealed record PolicyPreviewView
{
    /// <summary>The live apps checked.</summary>
    public int Checked { get; init; }

    /// <summary>One for each finding over an app's live version, by app.</summary>
    public IReadOnlyList<AffectedAppView> Affected { get; init; } = [];
}

/// <summary>A finding over an app's live version: the app, the version, the policy's rule and the finding itself.</summary>
/// <param name="App">The app's slug.</param>
/// <param name="Version">The live version's number.</param>
/// <param name="Rule">The policy's rule, such as <c>tools.maxRisk</c>.</param>
/// <param name="Code">The finding's code, such as <c>policy.tool.risk_exceeds</c>.</param>
/// <param name="Artefact">The agent plan the finding is about.</param>
/// <param name="Pointer">A JSON Pointer into that plan.</param>
public sealed record AffectedAppView(string App, int Version, string Rule, string Code, string Artefact, string Pointer)
{
    /// <summary>The rule's values: what the plan names and what the policy allows.</summary>
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = new Dictionary<string, string>();
}

/// <summary>The preview of a policy (L08, section 4.3; STU-GOV-2): <see cref="PolicyCheck"/> over the plans of every live version of the workspace,
/// read from <c>published_artefacts</c> and not from documents, so that it judges what would actually run. A flow is judged by the agent plans its
/// agent nodes pin. Nothing is saved.</summary>
public sealed class PolicyPreview(StudioDataSource source, PostgreSqlPolicyStore store, IWorkspaceContext workspace)
{
    /// <summary>The apps the policy would affect.</summary>
    public async Task<Result<PolicyPreviewView>> PreviewAsync(WorkspacePolicy? policy, CancellationToken ct)
    {
        if (workspace.Principal is not { } principal || !workspace.Holds(Permission.ManagePolicy))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner previews the workspace's policy.");
        }

        if (policy is null)
        {
            return new Error("studio.validation", "The body is the workspace's policy about to be saved.", ErrorKind.Validation);
        }

        if (PolicyValidation.Validate(policy) is { Count: > 0 } invalid)
        {
            return new Error("studio.validation", "The policy has values that are not valid.", ErrorKind.Validation) { Fields = invalid };
        }

        var effective = PolicyCombiner.Combine(store.Deployment, policy, 0);
        var apps = new List<(string Slug, string Name, int Version, List<(string Name, string Schema, byte[] Content)> Artefacts)>();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using (var command = tx.Command("""
                SELECT a.slug, a.name, a.live_version, p.name, p.schema, p.content
                  FROM prism_studio.apps a
                  JOIN prism_studio.design_versions v ON v.design_id = a.design_id AND v.number = a.live_version
                  LEFT JOIN prism_studio.published_artefacts p ON p.design_version_id = v.id AND p.test_expires_at IS NULL
                 WHERE a.live_version IS NOT NULL
                 ORDER BY a.slug, p.name
                """))
            {
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var slug = reader.GetString(0);
                    if (apps.Count == 0 || apps[^1].Slug != slug)
                    {
                        apps.Add((slug, reader.GetString(1), reader.GetInt32(2), []));
                    }

                    if (!reader.IsDBNull(3))
                    {
                        apps[^1].Artefacts.Add((reader.GetString(3), reader.GetString(4), (byte[])reader[5]));
                    }
                }
            }

            // A flow runs the agent plans its agent nodes pin, which belong to other designs' versions.
            foreach (var app in apps)
            {
                foreach (var (Name, Schema, Content) in app.Artefacts.Where(a => a.Schema == FlowPlan.Schema).ToList())
                {
                    foreach (var pinned in AgentsOf(FlowPlanReader.Read(Content)))
                    {
                        if (app.Artefacts.Any(a => a.Name == pinned.Name) || await ReadAgentAsync(tx, pinned.Name, pinned.Version, ct) is not { } found)
                        {
                            continue;
                        }

                        app.Artefacts.Add((pinned.Name, AgentPlan.Schema, found));
                    }
                }
            }

            await tx.CommitAsync(ct);
        }

        var affected = apps.SelectMany(app => app.Artefacts.Where(a => a.Schema == AgentPlan.Schema)
                .SelectMany(a => PolicyCheck.Check(AgentPlanReader.Read(a.Content), effective)
                    .Select(f => new AffectedAppView(app.Slug, app.Version, f.Arguments.GetValueOrDefault("rule") ?? f.Code, f.Code, a.Name, f.Pointer) { Arguments = f.Arguments })))
            .ToList();
        return new PolicyPreviewView { Checked = apps.Count, Affected = affected };
    }

    // The agent artefacts a flow's nodes pin, at any depth.
    private static IEnumerable<(string Name, string Version)> AgentsOf(FlowPlan plan)
    {
        static IEnumerable<FlowPlanNode> Nodes(IEnumerable<FlowPlanNode> nodes) => nodes.SelectMany(n => n.Body is { } body ? [n, .. Nodes(body.Nodes)] : new[] { n });
        return Nodes(plan.Graph.Nodes).SelectMany(n => n.References).Where(r => r.Kind == "agent" && r.Version is not null).Select(r => (r.Name, r.Version!)).Distinct();
    }

    private static async Task<byte[]?> ReadAgentAsync(StudioTransaction tx, string name, string version, CancellationToken ct)
    {
        await using var command = tx.Command("SELECT content FROM prism_studio.published_artefacts WHERE kind = 'agent' AND name = @n AND version = @v");
        command.Parameters.AddWithValue("n", name);
        command.Parameters.AddWithValue("v", version);
        return await command.ExecuteScalarAsync(ct) as byte[];
    }
}
