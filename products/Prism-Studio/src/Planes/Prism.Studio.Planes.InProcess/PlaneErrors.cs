using System.Diagnostics;
using System.Runtime.CompilerServices;
using Prism.Agents;
using Prism.Gateway;
using Prism.Studio.Planes;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Planes.InProcess;

/// <summary>Translates a component's exception to Studio's terms by the table of L06, section 4.</summary>
internal static class PlaneErrors
{
    public const string VersionConflict = "settings.version_conflict";

    /// <summary>Both components' code of settings that would widen what the deployment allows.</summary>
    public const string ExceedsDeployment = "settings.exceeds_deployment";

    public static async ValueTask<T> Call<T>(string plane, Func<ValueTask<T>> call, [CallerMemberName] string operation = "")
    {
        using var span = Begin(plane, operation);
        try
        {
            var result = await call();
            Count(plane, operation, StudioInstruments.Ok);
            return result;
        }
        catch (Exception exception) when (Translate(plane, exception) is { } translated)
        {
            End(span, plane, operation, translated);
            throw translated;
        }
        catch (PlaneException exception)
        {
            End(span, plane, operation, exception);
            throw;
        }
    }

    public static async ValueTask Call(string plane, Func<ValueTask> call, [CallerMemberName] string operation = "")
    {
        using var span = Begin(plane, operation);
        try
        {
            await call();
            Count(plane, operation, StudioInstruments.Ok);
        }
        catch (Exception exception) when (Translate(plane, exception) is { } translated)
        {
            End(span, plane, operation, translated);
            throw translated;
        }
        catch (PlaneException exception)
        {
            End(span, plane, operation, exception);
            throw;
        }
    }

    // studio.plane.call (L11, section 5): the plane, the operation, the binding and the outcome; never an argument.
    private static Activity? Begin(string plane, string operation)
    {
        var span = StudioTelemetry.Start(StudioTelemetry.Planes, "studio.plane.call", ActivityKind.Client);
        span?.SetTag(StudioInstruments.PlaneAttribute, plane);
        span?.SetTag(StudioInstruments.OperationAttribute, Operation(operation));
        span?.SetTag("prism.studio.binding", "in-process");
        return span;
    }

    private static void End(Activity? span, string plane, string operation, PlaneException exception)
    {
        span.Fail(exception.Error.Code);
        Count(plane, operation, exception.Error.Code);
    }

    private static void Count(string plane, string operation, string outcome) =>
        StudioInstruments.PlaneCalls.Add(1, new(StudioInstruments.PlaneAttribute, plane), new(StudioInstruments.OperationAttribute, Operation(operation)),
            new(StudioInstruments.OutcomeAttribute, outcome));

    // GetRunAsync → get_run: the operation as a bounded, stable name.
    private static string Operation(string member)
    {
        var name = member.EndsWith("Async", StringComparison.Ordinal) ? member[..^5] : member;
        var text = new System.Text.StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append('_');
            }

            text.Append(char.ToLowerInvariant(c));
        }

        return text.ToString();
    }

    /// <summary>A stream whose failures are translated as each item is read.</summary>
    public static async IAsyncEnumerable<T> Stream<T>(string plane, IAsyncEnumerable<T> source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var enumerator = source.GetAsyncEnumerator(ct);
        try
        {
            while (true)
            {
                T current;
                try
                {
                    if (!await enumerator.MoveNextAsync())
                    {
                        yield break;
                    }

                    current = enumerator.Current;
                }
                catch (Exception exception) when (Translate(plane, exception) is { } translated)
                {
                    throw translated;
                }

                yield return current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    public static PlaneException? Translate(string plane, Exception exception) => exception switch
    {
        PlaneException => null,
        OperationCanceledException => null,
        GatewayForbiddenException forbidden => Refused(plane, forbidden.Permission, exception),
        Prism.Agents.PermissionDeniedException denied => Refused(plane, denied.Permission, exception),
        GatewayConfigurationException { Code: VersionConflict } => Conflict(plane, exception),
        AgentException { Error.Code: VersionConflict } => Conflict(plane, exception),
        GatewayConfigurationException { Code: ExceedsDeployment } or AgentException { Error.Code: ExceedsDeployment } =>
            new PlaneException(StudioErrors.Create(StudioErrors.PolicyExceedsDeployment, exception.Message) with
            {
                Details = new Dictionary<string, string> { ["component"] = plane },
            }, exception),
        GatewayConfigurationException configuration => new PlaneException(new Error(configuration.Code, configuration.Message, ErrorKind.Unprocessable)
        {
            Fields = configuration.Errors.Select(e => new FieldError("settings", configuration.Code, e)).ToList(),
        }, exception),
        ModelException model => new PlaneException(new Error(model.Code, model.Message, KindOf(model)) { Retryable = model.Retryable }, exception),
        AgentException agent => new PlaneException(new Error(agent.Error.Code, agent.Error.Message, KindOf(agent.Error.Kind)) { Retryable = agent.Error.Retryable }, exception),
        TimeoutException or System.Net.Sockets.SocketException or System.Data.Common.DbException =>
            new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"The {plane} plane did not answer."), exception),
        _ => null,
    };

    public static PlaneException Refused(string plane, string permission, Exception? inner = null) =>
        new(StudioErrors.Create(StudioErrors.AuthComponentRefused, $"The {plane} component refused a call that Studio's role map allowed.") with
        {
            Details = new Dictionary<string, string> { ["component"] = plane, ["permission"] = permission },
        }, inner);

    public static PlaneConflictException Conflict(string plane, Exception? inner = null) =>
        new(StudioErrors.Create(StudioErrors.PlaneVersionConflict, $"The settings of {plane} changed since they were read."), inner);

    /// <summary>A request a plane cannot pass to its component as it stands. Its code is not one of L09's, which name no
    /// validation code of a plane: the request is Studio's own, and its module checks it before the plane sees it.</summary>
    public const string InvalidRequest = "studio.plane.invalid_request";

    public static PlaneException Invalid(string message) => new(new Error(InvalidRequest, message, ErrorKind.Validation));

    public static PlaneException NotFound(string what) => new(StudioErrors.Create(StudioErrors.NotFound, $"There is no such {what}."));

    private static ErrorKind KindOf(ModelException model) => model switch
    {
        QuotaExceededException or ModelThrottledException => ErrorKind.Limit,
        ModelUnknownException => ErrorKind.NotFound,
        ModelNotPermittedException => ErrorKind.Forbidden,
        GatewayUnavailableException or ModelUnavailableException or ModelTimeoutException => ErrorKind.Unavailable,
        _ => model.Retryable ? ErrorKind.Unavailable : ErrorKind.Unprocessable,
    };

    private static ErrorKind KindOf(Agents.ErrorKind kind) => kind switch
    {
        Agents.ErrorKind.Validation => ErrorKind.Validation,
        Agents.ErrorKind.Forbidden or Agents.ErrorKind.PolicyDenied => ErrorKind.Forbidden,
        Agents.ErrorKind.NotFound => ErrorKind.NotFound,
        Agents.ErrorKind.Conflict => ErrorKind.Conflict,
        Agents.ErrorKind.Unprocessable => ErrorKind.Unprocessable,
        Agents.ErrorKind.RateLimited or Agents.ErrorKind.LimitExceeded => ErrorKind.Limit,
        Agents.ErrorKind.DependencyFailed => ErrorKind.Unavailable,
        _ => ErrorKind.Unexpected,
    };
}

/// <summary>The one parser of a model target (L06, section 3.1).</summary>
public static class ModelTargets
{
    /// <summary><c>route:&lt;name&gt;</c>, <c>default:&lt;kind&gt;</c>, or <c>&lt;connection&gt;/&lt;model&gt;</c>.</summary>
    /// <exception cref="PlaneException"><c>studio.model.bad_target</c>.</exception>
    public static ModelTarget Parse(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.StartsWith("route:", StringComparison.Ordinal) && target.Length > 6)
        {
            return new ModelTarget.Route(target[6..]);
        }

        if (target.StartsWith("default:", StringComparison.Ordinal) && Enum.TryParse<ModelKind>(target[8..], ignoreCase: true, out var kind))
        {
            return new ModelTarget.Default(kind);
        }

        if (target.Contains('/', StringComparison.Ordinal) && ModelRef.TryParse(target, out var model))
        {
            return new ModelTarget.Model(model);
        }

        throw new PlaneException(StudioErrors.Create(StudioErrors.ModelBadTarget, $"'{target}' is not a model target: route:<name>, default:<kind> or <connection>/<model>."));
    }
}
