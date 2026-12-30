using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.AI;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Prompts;

/// <summary>A prompt and its latest version.</summary>
public sealed record PromptView(Guid Id, string Slug, string Name, int LatestVersion)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>The latest version, when there is one.</summary>
    public PromptVersionView? Latest { get; init; }
}

/// <summary>A version of a prompt: its text and the variables it declares.</summary>
public sealed record PromptVersionView(int Number, string Text, IReadOnlyList<string> Variables, string CreatedBy, DateTimeOffset CreatedAt)
{
    /// <summary>What is wrong with it: a variable used and not declared, or declared and not used.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];
}

/// <summary>The body of <c>POST /prompts/{slug}/versions</c>.</summary>
public sealed record PromptVersionBody
{
    /// <summary>The prompt's name, when the version is its first.</summary>
    public string? Name { get; init; }

    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>The text, with variables as <c>{{name}}</c>.</summary>
    public string? Text { get; init; }

    /// <summary>The variables it declares.</summary>
    public IReadOnlyList<string>? Variables { get; init; }
}

/// <summary>The body of <c>POST /prompts:draft</c> and <c>/prompts:improve</c>.</summary>
public sealed record PromptAssistBody
{
    /// <summary>What the prompt is for, for a draft.</summary>
    public string? Goal { get; init; }

    /// <summary>The text to improve.</summary>
    public string? Text { get; init; }

    /// <summary>The model, a target of the gateway; the workspace's default chat model when null.</summary>
    public string? Model { get; init; }
}

/// <summary>A suggestion of the model, which the builder accepts or not: nothing is saved.</summary>
public sealed record PromptSuggestion(string Text);

/// <summary>A line of the difference of two versions.</summary>
/// <param name="Kind"><c>same</c>, <c>added</c> or <c>removed</c>.</param>
/// <param name="Text">The line.</param>
public sealed record PromptDiffLine(string Kind, string Text);

/// <summary>A workspace's prompts (T8.5): text with declared variables, in numbered versions, a difference between two, and a model's help to draft
/// or improve one, through the model plane with the feature <c>studio.prompt.assist</c>. A builder makes them; a new version of a prompt is added
/// by whoever made it, by an administrator or the owner, or by one who holds a grant of editor or owner on it (L08, section 3.2).</summary>
public sealed partial class PromptService(StudioDataSource source, IWorkspaceContext workspace, IEnumerable<IModelPlane> models, TimeProvider time,
    IPermissionService? permissions = null)
{
    /// <summary>The feature a prompt's assistance is recorded under in the gateway's ledger.</summary>
    public const string AssistFeature = "studio.prompt.assist";

    /// <summary>The variables a text uses, in the order they first appear.</summary>
    public static IReadOnlyList<string> VariablesOf(string text) => [.. Variable().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    /// <summary>A text's findings against what it declares: <c>prompt.variable_undeclared</c> (an error) and <c>prompt.variable_unused</c> (a warning).</summary>
    public static IReadOnlyList<Finding> Check(string text, IReadOnlyList<string> declared)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(declared);
        var used = VariablesOf(text);
        return
        [
            .. used.Where(v => !declared.Contains(v, StringComparer.Ordinal)).Select(v => new Finding("prompt.variable_undeclared", FindingSeverity.Error, null, "/text", "prompt.variable_undeclared")
            {
                Arguments = new Dictionary<string, string> { ["variable"] = v },
            }),
            .. declared.Where(v => !used.Contains(v, StringComparer.Ordinal)).Select(v => new Finding("prompt.variable_unused", FindingSeverity.Warning, null, "/variables", "prompt.variable_unused")
            {
                Arguments = new Dictionary<string, string> { ["variable"] = v },
            }),
        ];
    }

    /// <summary>The prompts, each with its latest version.</summary>
    public async Task<Result<IReadOnlyList<PromptView>>> ListAsync(CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT p.id, p.slug, p.name, p.description, p.latest_version, v.text, v.variables, v.created_by, v.created_at
              FROM prism_studio.prompts p LEFT JOIN prism_studio.prompt_versions v ON v.prompt_id = p.id AND v.number = p.latest_version
             WHERE p.workspace_id = prism_studio.current_workspace() ORDER BY p.slug
            """);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var prompts = new List<PromptView>();
        while (await reader.ReadAsync(ct))
        {
            prompts.Add(new PromptView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(4))
            {
                Description = reader.IsDBNull(3) ? null : reader.GetString(3),
                Latest = reader.IsDBNull(5) ? null : Version(reader.GetInt32(4), reader.GetString(5), reader.GetFieldValue<string[]>(6), reader.GetString(7), reader.GetFieldValue<DateTimeOffset>(8)),
            });
        }

        return prompts;
    }

    /// <summary>Adds a version, making the prompt with its first; refused when the text uses a variable it does not declare.</summary>
    public async Task<Result<PromptVersionView>> AddVersionAsync(string slug, PromptVersionBody? body, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (!Slug().IsMatch(slug))
        {
            return Builder() ?? Invalid("slug", "A slug is lower-case letters, digits and hyphens, starting with a letter.");
        }

        // A new prompt is a builder's to make; a prompt that is there is changed by whoever made it, by a role that edits anyone's, or by a grant
        // on it (L08, section 3.2).
        if (await MadeByAsync(slug, ct) is not { } made)
        {
            if (Builder() is { } notBuilder)
            {
                return notBuilder;
            }
        }
        else if (!await CatalogueResources.MayAsync(workspace, permissions, Permission.Edit, CatalogueResources.Of(ResourceKinds.Prompt, made.Id, made.By), made.By, ct))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden,
                "Only whoever made the prompt, an administrator, the owner, or one granted editor or owner on it adds a version to it.");
        }

        if (body?.Text is not { Length: > 0 and <= 100_000 } text)
        {
            return Invalid("text", "A prompt has a text of 1 to 100,000 characters.");
        }

        var declared = body.Variables ?? [];
        if (declared.FirstOrDefault(v => !Name().IsMatch(v)) is { } bad)
        {
            return Invalid("variables", $"'{bad}' is not a variable's name.");
        }

        if (Check(text, declared).Where(f => f.Severity == FindingSeverity.Error).ToList() is { Count: > 0 } errors)
        {
            return new Error("studio.validation", "The text uses variables it does not declare.", ErrorKind.Validation)
            {
                Fields = [.. errors.Select(f => new FieldError("text", f.Code, $"The variable '{f.Arguments["variable"]}' is used and not declared."))],
            };
        }

        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var prompt = tx.Command("""
            INSERT INTO prism_studio.prompts (id, workspace_id, slug, name, description, created_by, created_at, updated_at) VALUES (@id, @w, @slug, @name, @description, @by, @now, @now)
            ON CONFLICT (workspace_id, slug) DO UPDATE SET latest_version = prompts.latest_version + 1, updated_at = EXCLUDED.updated_at,
                   description = coalesce(EXCLUDED.description, prompts.description)
            RETURNING id, latest_version
            """))
        {
            prompt.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
            prompt.Parameters.AddWithValue("w", principal.Workspace.Value);
            prompt.Parameters.AddWithValue("slug", slug);
            prompt.Parameters.AddWithValue("name", body.Name is { Length: > 0 and <= 100 } name ? name : slug);
            prompt.Parameters.AddWithValue("description", (object?)body.Description ?? DBNull.Value);
            prompt.Parameters.AddWithValue("by", principal.Subject);
            prompt.Parameters.AddWithValue("now", now);
            Guid id;
            int latest;
            await using (var reader = await prompt.ExecuteReaderAsync(ct))
            {
                await reader.ReadAsync(ct);
                (id, latest) = (reader.GetGuid(0), reader.GetInt32(1));
            }

            // A new prompt starts at version 0 and its first version is 1.
            var number = latest == 0 ? 1 : latest;
            if (latest == 0)
            {
                await using var first = tx.Command("UPDATE prism_studio.prompts SET latest_version = 1 WHERE id = @id");
                first.Parameters.AddWithValue("id", id);
                await first.ExecuteNonQueryAsync(ct);
            }

            await using var version = tx.Command("""
                INSERT INTO prism_studio.prompt_versions (workspace_id, prompt_id, number, text, variables, created_by, created_at) VALUES (@w, @id, @n, @text, @variables, @by, @now)
                """);
            version.Parameters.AddWithValue("w", principal.Workspace.Value);
            version.Parameters.AddWithValue("id", id);
            version.Parameters.AddWithValue("n", number);
            version.Parameters.AddWithValue("text", text);
            version.Parameters.AddWithValue("variables", declared.ToArray());
            version.Parameters.AddWithValue("by", principal.Subject);
            version.Parameters.AddWithValue("now", now);
            await version.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return Version(number, text, declared, principal.Subject, now);
        }
    }

    /// <summary>A version of a prompt.</summary>
    public async Task<Result<PromptVersionView>> GetVersionAsync(string slug, int number, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        return await ReadVersionAsync(slug, number, ct) is { } version ? version : StudioErrors.Create(StudioErrors.NotFound, "There is no such version.");
    }

    /// <summary>The difference of two versions, line by line.</summary>
    public async Task<Result<IReadOnlyList<PromptDiffLine>>> DiffAsync(string slug, int from, int to, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (await ReadVersionAsync(slug, from, ct) is not { } a || await ReadVersionAsync(slug, to, ct) is not { } b)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such version.");
        }

        return Result.Success(Diff(a.Text, b.Text));
    }

    /// <summary>A draft of a prompt for a goal, or an improvement of a text: one call of the model, whose suggestion is answered and not saved.</summary>
    public async Task<Result<PromptSuggestion>> AssistAsync(PromptAssistBody? body, bool improve, CancellationToken ct)
    {
        if (Builder() is { } refused)
        {
            return refused;
        }

        var ask = improve ? body?.Text : body?.Goal;
        if (ask is not { Length: > 0 and <= 20_000 })
        {
            return Invalid(improve ? "text" : "goal", improve ? "Give the text to improve." : "Say what the prompt is for.");
        }

        if (models.FirstOrDefault() is not { } model)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host has no model plane: a prompt cannot be drafted here.");
        }

        var principal = workspace.RequirePrincipal();
        var client = await model.GetChatClientAsync(principal, body!.Model ?? "default:chat", AssistFeature, new ModelTags { UserId = principal.Subject, Background = false }, ct);
        var instruction = improve
            ? "Improve the following instructions for an AI agent: make them clear, specific and well ordered. Keep every {{variable}} as it is. Answer with the instructions alone."
            : "Write instructions for an AI agent that does the following. Use {{name}} for a value given at run time. Answer with the instructions alone.";
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.System, instruction), new ChatMessage(ChatRole.User, ask)], cancellationToken: ct);
        return new PromptSuggestion(response.Text.Trim());
    }

    /// <summary>The difference of two texts by line, through their longest common sequence of lines.</summary>
    public static IReadOnlyList<PromptDiffLine> Diff(string before, string after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var a = before.Split('\n');
        var b = after.Split('\n');
        var lengths = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = a[i] == b[j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var lines = new List<PromptDiffLine>();
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y])
            {
                lines.Add(new("same", a[x++]));
                y++;
            }
            else if (lengths[x + 1, y] >= lengths[x, y + 1])
            {
                lines.Add(new("removed", a[x++]));
            }
            else
            {
                lines.Add(new("added", b[y++]));
            }
        }

        lines.AddRange(a.Skip(x).Select(l => new PromptDiffLine("removed", l)));
        lines.AddRange(b.Skip(y).Select(l => new PromptDiffLine("added", l)));
        return lines;
    }

    private async Task<PromptVersionView?> ReadVersionAsync(string slug, int number, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT v.number, v.text, v.variables, v.created_by, v.created_at FROM prism_studio.prompt_versions v JOIN prism_studio.prompts p ON p.id = v.prompt_id
             WHERE p.workspace_id = prism_studio.current_workspace() AND p.slug = @slug AND v.number = @n
            """);
        read.Parameters.AddWithValue("slug", slug);
        read.Parameters.AddWithValue("n", number);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? Version(reader.GetInt32(0), reader.GetString(1), reader.GetFieldValue<string[]>(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4))
            : null;
    }

    // The prompt of a slug and the subject that made it; null when the workspace has none.
    private async Task<(Guid Id, string By)?> MadeByAsync(string slug, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("SELECT id, created_by FROM prism_studio.prompts WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
        read.Parameters.AddWithValue("slug", slug);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetString(1)) : null;
    }

    private static PromptVersionView Version(int number, string text, IReadOnlyList<string> variables, string by, DateTimeOffset at) =>
        new(number, text, variables, by, at) { Findings = Check(text, variables) };

    private Error? Member() => workspace.Principal is null || workspace.IsKey || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace's prompts.")
        : null;

    private Error? Builder() => Member() ?? (!workspace.Holds(Permission.Create)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner writes prompts.")
        : null);

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    [GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_.-]*)\s*\}\}")]
    private static partial Regex Variable();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex Slug();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_.-]{0,62}$")]
    private static partial Regex Name();
}

/// <summary>The routes of prompts (L09, section 3.8).</summary>
public sealed class PromptEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var prompts = endpoints.MapWorkspaceGroup("prompts", "Catalogue");
        prompts.MapGet("/", async (PromptService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListPrompts").WithSummary("The workspace's prompts with their latest versions.").Produces<IReadOnlyList<PromptView>>();
        prompts.MapPost("/{slug}/versions", async (PromptService service, string slug, [FromBody] PromptVersionBody? body, CancellationToken ct) =>
                await service.AddVersionAsync(slug, body, ct) is var result && result.IsSuccess
                    ? Results.Json(result.Value, statusCode: StatusCodes.Status201Created)
                    : result.Error!.ToProblem())
            .WithName("AddPromptVersion").WithSummary("Adds a version of a prompt, making the prompt with its first.")
            .Produces<PromptVersionView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        prompts.MapGet("/{slug}/versions/{number:int}", async (PromptService service, string slug, int number, CancellationToken ct) => (await service.GetVersionAsync(slug, number, ct)).ToHttpResult())
            .WithName("GetPromptVersion").WithSummary("A version of a prompt, with its findings.").Produces<PromptVersionView>().ProducesProblem(StatusCodes.Status404NotFound);
        prompts.MapGet("/{slug}/diff", async (PromptService service, string slug, int from, int to, CancellationToken ct) => (await service.DiffAsync(slug, from, to, ct)).ToHttpResult())
            .WithName("DiffPromptVersions").WithSummary("The difference of two versions, line by line.").Produces<IReadOnlyList<PromptDiffLine>>().ProducesProblem(StatusCodes.Status404NotFound);
        endpoints.MapWorkspaceGroup("prompts:draft", "Catalogue").MapPost("/", async (PromptService service, [FromBody] PromptAssistBody? body, CancellationToken ct) =>
                (await service.AssistAsync(body, improve: false, ct)).ToHttpResult())
            .WithName("DraftPrompt").WithSummary("A model's draft of a prompt for a goal; nothing is saved.").Produces<PromptSuggestion>();
        endpoints.MapWorkspaceGroup("prompts:improve", "Catalogue").MapPost("/", async (PromptService service, [FromBody] PromptAssistBody? body, CancellationToken ct) =>
                (await service.AssistAsync(body, improve: true, ct)).ToHttpResult())
            .WithName("ImprovePrompt").WithSummary("A model's improvement of a prompt; nothing is saved.").Produces<PromptSuggestion>();
    }
}
