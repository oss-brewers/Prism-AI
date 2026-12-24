namespace PrismRag.Testing.Infrastructure;

/// <summary>
/// Keeps the coverage collector to the test host (D-R1-64, D-R1-71). The collector attaches through environment variables,
/// which every process the tests start inherits. On Linux such a process joins the test host's own session, and from then
/// on the host's hits are lost and methods compiled for the first time can be invalid programs. The collector reads the
/// variables when a process starts, so the host stays measured once they are gone.
/// </summary>
public static class CoverageSession
{
    private static readonly string[] _prefixes = ["CORECLR_", "CODE_COVERAGE_", "MicrosoftInstrumentationEngine_"];

    /// <summary>
    /// Takes the collector's variables out of this process's environment, so that the processes it starts are not
    /// measured. A test project that starts .NET processes calls it from a module initializer.
    /// </summary>
    public static void KeepToThisProcess()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(IsCollectorVariable).ToList())
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    /// <summary>True for a variable that attaches the coverage collector to a process.</summary>
    /// <param name="name">The variable's name.</param>
    public static bool IsCollectorVariable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Array.Exists(_prefixes, prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
