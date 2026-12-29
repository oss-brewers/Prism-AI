using System.Reflection;
using Prism.Studio.Planes;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>Without Prism-RAG the context plane is absent (STU-CTX-1; L06, section 7): not available, no bindings, healthy, and every other
/// member <c>studio.context.not_installed</c>.</summary>
public sealed class NullContextPlaneTests
{
    private static readonly Principal Ana = new(new WorkspaceId("acme"), "user:ana", PrincipalKind.User);

    [Fact]
    public async Task It_is_not_available_has_no_binding_and_never_makes_a_host_unready()
    {
        var plane = NullContextPlane.Instance;
        plane.Component.Should().Be("prism-rag");
        plane.IsAvailable.Should().BeFalse();
        plane.Bindings(Ana.Workspace).Should().BeEmpty();
        var health = await plane.CheckAsync(TestContext.Current.CancellationToken);
        health.Reachable.Should().BeTrue();
        health.Supported.Should().BeTrue();
    }

    // Each member by its signature, since some have overloads.
    public static TheoryData<string> Members() =>
        [.. typeof(IContextPlane).GetMethods().Where(m => m.Name.EndsWith("Async", StringComparison.Ordinal) && m.Name != nameof(IPlane.CheckAsync)).Select(Signature)];

    private static string Signature(MethodInfo method) => $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})";

    [Theory]
    [MemberData(nameof(Members))]
    public async Task Every_other_member_is_not_installed(string member)
    {
        var method = typeof(NullContextPlane).GetMethods().Single(m => Signature(m) == member);
        var arguments = method.GetParameters().Select(p => p.ParameterType switch
        {
            var t when t == typeof(Principal) => Ana,
            var t when t == typeof(string) => "binding",
            var t when t == typeof(CancellationToken) => TestContext.Current.CancellationToken,
            var t when t.IsValueType => Activator.CreateInstance(t),
            _ => null,
        }).ToArray();

        var call = () =>
        {
            try
            {
                return method.Invoke(NullContextPlane.Instance, arguments);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                throw exception.InnerException;
            }
        };
        call.Should().Throw<PlaneException>().Which.Error.Code.Should().Be(StudioErrors.ContextNotInstalled);
    }
}
