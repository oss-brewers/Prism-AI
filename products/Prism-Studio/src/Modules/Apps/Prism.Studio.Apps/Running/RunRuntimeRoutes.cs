using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Apps.Running;

/// <summary>The settings of the runtime's routes of the apps part, from <c>Prism:Studio:Artefacts</c> (L11, section 1).</summary>
public sealed class RunRuntimeRouteOptions
{
    /// <summary>The subjects of the runtime hosts that may read a run's identity and read and write its passages: a service token's <c>sub</c>.</summary>
    public IList<string> RuntimeHosts { get; } = [];
}

/// <summary>The runtime's routes on the apps part (L09, section 7; T10.5), for a runtime host that is not given access to Studio's schema: a run's
/// identity, as <see cref="IRunIdentities"/> finds it from the run's link, and the passages its knowledge retrieved, which the end of the apps part's
/// turn reads to have Prism-RAG attribute the answer. As on the design part's runtime routes, a service token of the audience <c>prism-studio</c> is
/// required, its subject must be on <c>Prism:Studio:Artefacts:RuntimeHosts</c>, and its workspace must be the path's. A run that is not known
/// answers 204 for its identity and no passages, never 404, so that the runtime tells a run without identity from an address that is not an apps
/// part's. Audit is not taken here: the passages are a run's working data, not a change a person made. The routes are not part of Studio's public
/// description.</summary>
public sealed partial class RunRuntimeRoutes : IEndpointModule
{
    /// <summary>The prefix of the routes, which the design part's runtime routes share.</summary>
    public const string Prefix = "/api/v1/runtime/runs";

    /// <summary>The audience of the tokens the routes take.</summary>
    public const string Audience = "prism-studio";

    /// <summary>The most passages one call records.</summary>
    public const int MostPassages = 1_000;

    // As run_passages holds them: a binding's name, a chunk's identifier, Prism-RAG's signed handle.
    private const int MostChunk = 500, MostRef = 4_000;
    private static readonly string[] Audiences = [Audience];

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var runs = endpoints.MapGroup(Prefix).ExcludeFromDescription().AllowAnonymous();
        runs.MapGet("/{workspace}/{run}/identity", async (HttpContext context, string workspace, string run, IRunIdentities identities, CancellationToken ct) =>
            {
                if (await AuthoriseAsync(context, workspace, run, ct) is { } refused)
                {
                    return refused;
                }

                var identity = await identities.FindAsync(new WorkspaceId(workspace), new RunId(run), ct);
                if (identity is null)
                {
                    return Results.NoContent();
                }

                var principal = identity.Principal;
                return Results.Json(new
                {
                    principal = new
                    {
                        subject = principal.Subject,
                        kind = principal.Kind.ToString(),
                        groups = principal.Groups,
                        permissions = principal.Permissions.Order(StringComparer.Ordinal).ToArray(),
                    },
                    datasets = identity.Datasets,
                });
            })
            .WithName("GetRuntimeRunIdentity");
        runs.MapGet("/{workspace}/{run}/passages", async (HttpContext context, string workspace, string run, IRunPassages passages, CancellationToken ct) =>
            {
                if (await AuthoriseAsync(context, workspace, run, ct) is { } refused)
                {
                    return refused;
                }

                var recorded = await passages.ListAsync(new WorkspaceId(workspace), new RunId(run), ct);
                return Results.Json(new { passages = recorded.Select(p => new { number = p.Number, binding = p.Binding, chunk = p.Chunk, @ref = p.Ref }) });
            })
            .WithName("ListRuntimeRunPassages");
        runs.MapPost("/{workspace}/{run}/passages", async (HttpContext context, string workspace, string run, IRunPassages passages, CancellationToken ct) =>
            {
                if (await AuthoriseAsync(context, workspace, run, ct) is { } refused)
                {
                    return refused;
                }

                var (read, problem) = await ReadPassagesAsync(context.Request, ct);
                if (problem is not null)
                {
                    return problem.ToProblem();
                }

                await passages.AddAsync(new WorkspaceId(workspace), new RunId(run), read, ct);
                return Results.NoContent();
            })
            .WithName("AddRuntimeRunPassages");
    }

    // { "passages": [ { "number", "binding", "chunk", "ref" } ] }: each number at least 1, a binding's name and a chunk, at most MostPassages.
    private static async Task<(IReadOnlyList<RunPassage> Passages, Error? Problem)> ReadPassagesAsync(HttpRequest request, CancellationToken ct)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(request.Body, default, ct);
        }
        catch (JsonException)
        {
            return ([], Invalid("passages", "The body is not JSON."));
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("passages", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return ([], Invalid("passages", "The body names its passages in an array 'passages'."));
            }

            if (items.GetArrayLength() > MostPassages)
            {
                return ([], Invalid("passages", $"One call records at most {MostPassages} passages."));
            }

            var passages = new List<RunPassage>(items.GetArrayLength());
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out var n) || n < 1
                    || Text(item, "binding", 63) is not { } binding || !BindingName().IsMatch(binding) || Text(item, "chunk", MostChunk) is not { } chunk)
                {
                    return ([], Invalid("passages", $"Each passage has a number of at least 1, a binding's name and a chunk of at most {MostChunk} characters."));
                }

                var reference = item.TryGetProperty("ref", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                if (reference is { Length: > MostRef })
                {
                    return ([], Invalid("passages", $"A passage's ref has at most {MostRef} characters."));
                }

                passages.Add(new RunPassage(n, binding, chunk) { Ref = reference });
            }

            return (passages, null);
        }
    }

    private static string? Text(JsonElement item, string name, int most) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && text.Length <= most ? text : null;

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex BindingName();

    private static Error Invalid(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    // The token is verified, its subject must be a configured runtime host, and its workspace the path's; the run must be a run's identifier.
    private static async Task<IResult?> AuthoriseAsync(HttpContext context, string workspace, string run, CancellationToken ct)
    {
        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var validator = context.RequestServices.GetService<ServiceTokenValidator>();
        if (validator is null || await validator.ValidateAsync(token, Audiences, ct) is not { } verified)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "The runtime's routes need a service token of a runtime host.").ToProblem();
        }

        var options = context.RequestServices.GetRequiredService<RunRuntimeRouteOptions>();
        if (!options.RuntimeHosts.Contains(verified.Principal.Subject, StringComparer.Ordinal))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "The caller is not one of the runtime hosts the deployment lists.").ToProblem();
        }

        if (!WorkspaceId.TryParse(workspace, out var path) || path != verified.Principal.Workspace)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "The token is not of the workspace the path names.").ToProblem();
        }

        return string.IsNullOrWhiteSpace(run) || run.Length > 128 ? Invalid("run", "The path does not name a run's identifier.").ToProblem() : null;
    }
}

/// <summary>Registers the runtime's routes of the apps part.</summary>
public static class RunRuntimeRoutesServiceCollectionExtensions
{
    /// <summary>Adds the routes and the verifier of service tokens by the host's published keys, for the issuer the design part is. The run's
    /// identity and passages are the Apps module's (<c>AddPrismStudioApps</c>).</summary>
    public static IServiceCollection AddPrismStudioRunRuntimeRoutes(this IServiceCollection services, RunRuntimeRouteOptions options, string issuer)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new ServiceTokenValidator(sp.GetRequiredService<SigningKeyRing>(), issuer, sp.GetRequiredService<TimeProvider>()));
        services.AddEndpointModule<RunRuntimeRoutes>();
        return services;
    }
}
