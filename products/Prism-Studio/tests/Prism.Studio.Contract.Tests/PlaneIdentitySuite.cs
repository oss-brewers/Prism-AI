using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using static Prism.Studio.Contract.Tests.Contract;

namespace Prism.Studio.Contract.Tests;

/// <summary>T12.5, <c>PlaneIdentitySuite</c> (STU-SEC-2; design 09, section 5.3) on the HTTP bindings: every member of the three planes that acts
/// for a principal is called for every role, with made-up arguments, against the components' APIs as the runtime role serves them; each request
/// that reaches a component carries a service token for that component's audience, with the workspace as the tenant, the person as the subject,
/// the person's groups, exactly the permissions the role maps to in that component, and a lifetime of at most five minutes. A member the binding
/// cannot carry answers <c>studio.plane.unsupported</c> and sends nothing. The in-process bindings are held by <c>PlaneIdentityTests</c> of
/// <c>Prism.Studio.Planes.InProcess.Tests</c>, every member for every role over the components' services; the two together are the suite.</summary>
[Trait("Category", "Security")]
public sealed class PlaneIdentitySuite(InProcessBinding host)
{
    private static readonly WorkspaceRole[] Roles = [WorkspaceRole.Viewer, WorkspaceRole.Builder, WorkspaceRole.Admin, WorkspaceRole.Owner];

    // The members that send a request to their component when called with made-up arguments; a binding that stops sending its token lowers it.
    private const int MinimumReached = 40;

    [Fact]
    public async Task Every_member_of_every_plane_over_HTTP_carries_the_tenant_the_person_and_exactly_the_roles_permissions_for_each_role()
    {
        var http = new HttpBinding(host);
        var workspace = NewWorkspace();
        await http.Agents.EnsureTenantAsync(Provisioning(workspace), TestContext.Current.CancellationToken);
        var planes = new (Type Contract, object Plane, string Component)[]
        {
            (typeof(IModelPlane), http.Models, PermissionMap.Gateway),
            (typeof(IAgentPlane), http.Agents, PermissionMap.Agents),
            (typeof(IRunPlane), http.Runs, PermissionMap.Workflow),
        };

        var findings = new List<string>();
        var reached = new SortedSet<string>(StringComparer.Ordinal);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        var silent = new SortedSet<string>(StringComparer.Ordinal);
        var tokens = 0;
        foreach (var role in Roles)
        {
            var person = Member(workspace, role, ApproverGroup);
            foreach (var (contract, plane, component) in planes)
            {
                foreach (var member in contract.GetMethods().Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(Principal))).OrderBy(m => m.Name, StringComparer.Ordinal))
                {
                    var name = $"{contract.Name}.{member.Name}";
                    var before = http.Calls.Count;
                    var refusal = await CallAsync(plane, member, person);
                    var calls = http.Calls.Skip(before).ToList();
                    if (refusal == StudioErrors.PlaneUnsupported)
                    {
                        unsupported.Add(name);
                        if (calls.Count > 0)
                        {
                            findings.Add($"{name} for {role}: unsupported, yet it sent {calls.Count} request(s)");
                        }

                        continue;
                    }

                    if (calls.Count == 0)
                    {
                        silent.Add(name);
                        continue;
                    }

                    reached.Add(name);
                    foreach (var (path, token) in calls)
                    {
                        tokens++;
                        if (token is null)
                        {
                            findings.Add($"{name} for {role}: {path} without a token");
                            continue;
                        }

                        var claims = HttpBinding.Claims(token);
                        var expected = PermissionMap.For(role, component).Order(StringComparer.Ordinal).ToList();
                        var carried = claims.TryGetProperty("prism_permission", out var p) ? p.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal).ToList() : [];
                        var groups = claims.TryGetProperty("groups", out var g) ? g.EnumerateArray().Select(x => x.GetString()).ToList() : [];
                        var lifetime = claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64();
                        if (claims.GetProperty("aud").GetString() != component)
                        {
                            findings.Add($"{name} for {role}: {path} with the audience {claims.GetProperty("aud")}, not {component}");
                        }

                        if (claims.GetProperty("tenant_id").GetString() != workspace.Value || claims.GetProperty("sub").GetString() != "user:ana")
                        {
                            findings.Add($"{name} for {role}: {path} for {claims.GetProperty("tenant_id")} as {claims.GetProperty("sub")}");
                        }

                        if (!carried.SequenceEqual(expected))
                        {
                            findings.Add($"{name} for {role}: {path} carries [{string.Join(", ", carried)}], not the role's [{string.Join(", ", expected)}]");
                        }

                        if (!groups.SequenceEqual([ApproverGroup]))
                        {
                            findings.Add($"{name} for {role}: {path} with the groups [{string.Join(", ", groups)}]");
                        }

                        if (lifetime is < 1 or > 300)
                        {
                            findings.Add($"{name} for {role}: {path} with a token of {lifetime} s");
                        }
                    }
                }
            }
        }

        RequirementEvidence.Write("STU-SEC-2", nameof(PlaneIdentitySuite), new
        {
            binding = "http",
            roles = Roles.Select(r => r.ToString()).ToList(),
            membersReached = reached.ToList(),
            membersUnsupported = unsupported.ToList(),
            membersSendingNothing = silent.ToList(),
            tokensChecked = tokens,
            findings,
            inProcess = "PlaneIdentityTests (Prism.Studio.Planes.InProcess.Tests): every member of the three in-process planes for every role",
        });
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"STU-SEC-2 over HTTP: {reached.Count} members reached, {unsupported.Count} unsupported, {silent.Count} sent nothing; {tokens} tokens checked for {Roles.Length} roles");

        findings.Should().BeEmpty();
        reached.Count.Should().BeGreaterThanOrEqualTo(MinimumReached, string.Join(", ", reached));
        reached.Should().Contain(m => m.StartsWith(nameof(IModelPlane), StringComparison.Ordinal))
            .And.Contain(m => m.StartsWith(nameof(IAgentPlane), StringComparison.Ordinal))
            .And.Contain(m => m.StartsWith(nameof(IRunPlane), StringComparison.Ordinal));
    }

    /// <summary>Calls a member with made-up arguments; the code of a plane's refusal, or null.</summary>
    private static async Task<string?> CallAsync(object plane, MethodInfo member, Principal principal)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var result = member.Invoke(plane, [.. member.GetParameters().Select(p => Make(p.ParameterType, principal, stop.Token))]);
            await DrainAsync(result, stop.Token);
            return null;
        }
        catch (Exception exception)
        {
            var inner = exception is TargetInvocationException { InnerException: { } thrown } ? thrown : exception;
            return inner is PlaneException refused ? refused.Error.Code : null;
        }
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

    // As PlaneCalls of the in-process tests: a value of each type, made up.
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

        if (type == typeof(Stream))
        {
            return new MemoryStream();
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

        if (type.GetConstructor([typeof(string)]) is { } fromText)
        {
            try
            {
                return fromText.Invoke(["run_1"]);
            }
            catch (TargetInvocationException)
            {
            }
        }

        if (type.GetConstructor(Type.EmptyTypes) is { } empty)
        {
            return empty.Invoke(null);
        }

        if (type.GetConstructors().OrderBy(c => c.GetParameters().Length).FirstOrDefault() is { } constructor)
        {
            try
            {
                return constructor.Invoke([.. constructor.GetParameters().Select(p => Make(p.ParameterType, principal, ct))]);
            }
            catch (TargetInvocationException)
            {
            }
        }

        return type.IsValueType ? Activator.CreateInstance(type) : RuntimeHelpers.GetUninitializedObject(type);
    }
}
