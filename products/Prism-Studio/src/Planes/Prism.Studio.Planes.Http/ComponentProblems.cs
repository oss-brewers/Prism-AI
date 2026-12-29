using System.Text.Json;

namespace Prism.Studio.Planes.Http;

/// <summary>A component's refusal in Studio's terms, by the table of L06, section 4. The three components write their errors in three forms:
/// Prism-Agents a problem document with <c>code</c> and <c>retryable</c>; Prism Gateway an object <c>error</c> with <c>code</c>, <c>message</c> and
/// <c>retryable</c>; Prism AI Workflow a problem document with a <c>title</c> and no code, whose title is then made the code
/// (<c>workflow.instance_already_terminal</c>). The component's code is kept wherever there is one.</summary>
public static class ComponentProblems
{
    /// <summary>Both components' code of a settings document that changed since it was read.</summary>
    public const string VersionConflict = "settings.version_conflict";

    /// <summary>Both components' code of settings that would widen what the deployment allows.</summary>
    public const string ExceedsDeployment = "settings.exceeds_deployment";

    private static readonly HashSet<string> Refusals = new(StringComparer.Ordinal) { "auth.forbidden", "gateway.forbidden", "gateway.unauthenticated", "tenant.unresolved" };

    /// <summary>The error of a response that is not a success.</summary>
    /// <param name="component">The component that answered.</param>
    /// <param name="status">The status.</param>
    /// <param name="body">The body, when there was one.</param>
    /// <param name="permission">The permission the route needs, named in a refusal so that a disagreement of the role map and the component shows.</param>
    public static PlaneException Translate(string component, int status, string? body, string? permission)
    {
        var (code, message, retryable, fields) = Read(component, body);
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["component"] = component };
        if (code is not null)
        {
            details["componentCode"] = code;
        }

        if ((status is 401 || (status is 403 && (code is null || Refusals.Contains(code)))))
        {
            if (permission is not null)
            {
                details["permission"] = permission;
            }

            return new PlaneException(StudioErrors.Create(StudioErrors.AuthComponentRefused, $"{component} refused a call that Studio's role map allowed: {message ?? Said(status)}")
                with
            { Details = details });
        }

        if (status is 412 or 428 || code == VersionConflict)
        {
            return new PlaneConflictException(StudioErrors.Create(StudioErrors.PlaneVersionConflict, $"The settings of {component} changed since they were read.") with { Details = details });
        }

        if (code == ExceedsDeployment)
        {
            return new PlaneException(StudioErrors.Create(StudioErrors.PolicyExceedsDeployment, message ?? "The settings go beyond what the deployment allows.") with { Details = details });
        }

        if (status == 404 && (code is null || code.EndsWith(".not_found", StringComparison.Ordinal) || code.EndsWith(".unknown", StringComparison.Ordinal)))
        {
            return new PlaneException(new Error(StudioErrors.NotFound, message ?? "There is no such thing.", ErrorKind.NotFound) { Details = details });
        }

        if (status == 501)
        {
            return new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, $"{component} at this address does not offer it: {message ?? Said(status)}") with { Details = details });
        }

        return new PlaneException(new Error(code ?? Fallback(component, status), message ?? Said(status), KindOf(status)) { Retryable = retryable, Fields = fields, Details = details });
    }

    private static (string? Code, string? Message, bool Retryable, IReadOnlyList<FieldError> Fields) Read(string component, string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return (null, null, false, []);
        }

        try
        {
            var root = JsonElement.Parse(body);
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null, false, []);
            }

            // Prism Gateway's form: {"error": {"code", "message", "retryable"}}.
            var problem = root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object ? error : root;
            var code = problem.Str("code");
            var title = problem.Str("title");
            var message = problem.Str("detail") ?? problem.Str("message") ?? title;
            var fields = new List<FieldError>();
            if (problem.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in errors.EnumerateObject())
                {
                    foreach (var said in field.Value.ValueKind == JsonValueKind.Array ? field.Value.EnumerateArray() : Enumerable.Empty<JsonElement>())
                    {
                        fields.Add(new FieldError(field.Name, "invalid", said.ToString()));
                    }
                }
            }

            if (code is null && component == Components.Workflow && title is { Length: > 0 } && fields.Count == 0)
            {
                code = "workflow." + Slug(title);
            }

            return (code, message, problem.Bool("retryable"), fields);
        }
        catch (JsonException)
        {
            // A body that is not a problem: the status decides.
            return (null, null, false, []);
        }
    }

    /// <summary>A title as a code: lower case, words joined by underscores (<c>Instance already terminal</c> → <c>instance_already_terminal</c>).</summary>
    internal static string Slug(string title)
    {
        var text = new System.Text.StringBuilder(title.Length);
        foreach (var c in title.Trim())
        {
            if (char.IsLetterOrDigit(c))
            {
                text.Append(char.ToLowerInvariant(c));
            }
            else if (text.Length > 0 && text[^1] != '_')
            {
                text.Append('_');
            }
        }

        return text.ToString().TrimEnd('_');
    }

    private static string Fallback(string component, int status) => status switch
    {
        400 => "studio.validation",
        409 => $"{Short(component)}.conflict",
        429 => $"{Short(component)}.limit",
        _ => $"{Short(component)}.refused",
    };

    private static string Short(string component) => component.StartsWith("prism-", StringComparison.Ordinal) ? component[6..] : component;

    private static string Said(int status) => $"it answered {status}";

    private static ErrorKind KindOf(int status) => status switch
    {
        400 => ErrorKind.Validation,
        404 => ErrorKind.NotFound,
        409 => ErrorKind.Conflict,
        412 => ErrorKind.PreconditionFailed,
        413 => ErrorKind.TooLarge,
        422 => ErrorKind.Unprocessable,
        423 => ErrorKind.Locked,
        429 => ErrorKind.Limit,
        403 => ErrorKind.Forbidden,
        _ => ErrorKind.Unprocessable,
    };
}
