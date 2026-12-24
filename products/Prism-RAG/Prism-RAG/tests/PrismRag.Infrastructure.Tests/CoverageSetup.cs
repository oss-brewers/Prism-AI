using System.Runtime.CompilerServices;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests;

/// <summary>These tests start .NET processes, which must not join the test host's coverage session (D-R1-64, D-R1-71).</summary>
internal static class CoverageSetup
{
    [ModuleInitializer]
    internal static void Initialize() => CoverageSession.KeepToThisProcess();
}
