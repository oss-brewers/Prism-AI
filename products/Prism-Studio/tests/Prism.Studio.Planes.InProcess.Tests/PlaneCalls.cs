using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using NSubstitute;
using NSubstitute.Core;
using Prism.Agents;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Gateway.Management;
using Prism.Gateway.Storage;
using Prism.Gateway.Usage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;

namespace Prism.Studio.Planes.InProcess.Tests;

/// <summary>Calls every member of the in-process planes over substituted component services, with made-up arguments, and gathers each caller
/// the services were handed (T4.3, PlaneIdentityTests). A member that stops before it reaches a component hands nothing, which the test
/// reports; what is handed must carry exactly the mapped permissions.</summary>
internal static class PlaneCalls
{
    /// <summary>A plane, its component and the services behind it.</summary>
    internal sealed record Bound(string Component, Type Contract, object Plane, IReadOnlyList<object> Services);

    /// <summary>The planes, each over fresh substitutes.</summary>
    public static IReadOnlyList<Bound> Planes()
    {
        var tenants = Substitute.For<ITenantAdministration>();
        var runner = Substitute.For<IAgentRunner>();
        var host = Substitute.For<IRunHost>();
        var control = Substitute.For<IRunControl>();
        var reader = Substitute.For<IRunReader>();
        var auditWriter = Substitute.For<IAuditWriter>();
        var auditReader = Substitute.For<IAuditReader>();
        var agents = new InProcessAgentPlane(new AgentServices(tenants, runner, host, control, reader, auditWriter, auditReader, new List<ISandboxProvider>()), TimeProvider.System);

        var administration = Substitute.For<IGatewayAdministration>();
        var catalogue = Substitute.For<IModelCatalogue>();
        var usage = Substitute.For<IUsageReader>();
        var gateway = Substitute.For<IModelGateway>();
        var models = new InProcessModelPlane(administration, catalogue, usage, gateway);

        var workflow = new WorkflowServices(
            Substitute.For<IInstanceLauncher>(), Substitute.For<IInstanceControl>(), Substitute.For<IApprovalService>(), Substitute.For<IApprovalStore>(),
            Substitute.For<IInstanceStore>(), Substitute.For<IEventStore>(), Substitute.For<IInstanceEraser>(), Substitute.For<IDomainEventPublisher>());
        var runs = new InProcessRunPlane(workflow, TimeProvider.System);

        return
        [
            new(ComponentPermissions.Agents, typeof(IAgentPlane), agents, [tenants, runner, host, control, reader, auditWriter, auditReader]),
            new(ComponentPermissions.Gateway, typeof(IModelPlane), models, [administration, catalogue, usage, gateway]),
            new(ComponentPermissions.Workflow, typeof(IRunPlane), runs,
                [workflow.Launcher, workflow.Control, workflow.Approvals, workflow.ApprovalStore, workflow.Instances, workflow.Events, workflow.Eraser, workflow.Publisher]),
        ];
    }

    /// <summary>The members of a plane's contract that act for a principal.</summary>
    public static IEnumerable<MethodInfo> MembersOf(Type contract) =>
        contract.GetMethods().Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(Principal))).OrderBy(m => m.Name, StringComparer.Ordinal);

    /// <summary>Calls one member as the principal, and answers the callers the plane's services were handed by it.</summary>
    public static async Task<IReadOnlyList<ClaimsPrincipal>> CallAsync(Bound bound, MethodInfo member, Principal principal)
    {
        foreach (var service in bound.Services)
        {
            service.ClearReceivedCalls();
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var arguments = member.GetParameters().Select(p => Make(p.ParameterType, principal, stop.Token)).ToArray();
        try
        {
            var result = member.Invoke(bound.Plane, arguments);
            await DrainAsync(result, stop.Token);
        }
        catch (Exception)
        {
            // A made-up argument or a substitute's empty answer may stop the member after its call; the call is what is examined.
        }

        return [.. bound.Services.SelectMany(s => s.ReceivedCalls()).SelectMany(c => c.GetArguments()).OfType<ClaimsPrincipal>()];
    }

    private static async Task DrainAsync(object? result, CancellationToken ct)
    {
        switch (result)
        {
            case Task task:
                await task.WaitAsync(ct);
                break;
            case null:
                break;
            default:
                var type = result.GetType();
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>))
                {
                    await ((Task)type.GetMethod("AsTask")!.Invoke(result, null)!).WaitAsync(ct);
                }
                else if (result is ValueTask plain)
                {
                    await plain.AsTask().WaitAsync(ct);
                }
                else if (type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>)) is { } stream)
                {
                    var enumerator = stream.GetMethod("GetAsyncEnumerator")!.Invoke(result, [ct])!;
                    var next = (ValueTask<bool>)enumerator.GetType().GetMethod("MoveNextAsync")!.Invoke(enumerator, null)!;
                    await next.AsTask().WaitAsync(ct);
                }

                break;
        }
    }

    private static object? Make(Type type, Principal principal, CancellationToken ct)
    {
        if (type == typeof(Principal))
        {
            return principal;
        }

        if (type == typeof(CancellationToken))
        {
            return ct;
        }

        if (Nullable.GetUnderlyingType(type) is not null)
        {
            return null;
        }

        if (type == typeof(string))
        {
            return "x";
        }

        if (type == typeof(JsonElement))
        {
            return JsonElement.Parse("{}");
        }

        if (type.IsEnum)
        {
            return Enum.GetValues(type).GetValue(0);
        }

        if (type.IsPrimitive || type == typeof(decimal))
        {
            return Convert.ChangeType(1, type, System.Globalization.CultureInfo.InvariantCulture);
        }

        if (type == typeof(Guid))
        {
            return Guid.NewGuid();
        }

        if (type == typeof(DateTimeOffset))
        {
            return DateTimeOffset.UnixEpoch;
        }

        if (type == typeof(TimeSpan))
        {
            return TimeSpan.FromSeconds(1);
        }

        if (type.IsArray)
        {
            return Array.CreateInstance(type.GetElementType()!, 0);
        }

        if (type.IsGenericType && type.GetGenericArguments() is [var item] && typeof(IEnumerable).IsAssignableFrom(type) && type.IsInterface)
        {
            return Array.CreateInstance(item, 0);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() is var open && (open == typeof(IReadOnlyDictionary<,>) || open == typeof(IDictionary<,>)))
        {
            return Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(type.GetGenericArguments()));
        }

        if (type.IsInterface || type.IsAbstract)
        {
            return null;
        }

        // A value object made from a string, such as a run's id.
        if (type.GetConstructor([typeof(string)]) is { } fromText)
        {
            return fromText.Invoke(["run_1"]);
        }

        if (type.GetConstructor(Type.EmptyTypes) is { } empty)
        {
            return empty.Invoke(null);
        }

        // A record with a constructor of values: made from made-up values in turn.
        if (type.GetConstructors().OrderBy(c => c.GetParameters().Length).FirstOrDefault() is { } constructor)
        {
            try
            {
                return constructor.Invoke([.. constructor.GetParameters().Select(p => Make(p.ParameterType, principal, ct))]);
            }
            catch (TargetInvocationException)
            {
                // Its constructor refused the made-up values.
            }
        }

        return type.IsValueType ? Activator.CreateInstance(type) : RuntimeHelpers.GetUninitializedObject(type);
    }
}
