using PrismRag.Testing.Infrastructure;

namespace PrismRag.Testing.Tests;

/// <summary>The coverage collector is kept to the test host (D-R1-64, D-R1-71).</summary>
[Trait("Category", "Unit")]
public sealed class CoverageSessionTests
{
    [Theory]
    [InlineData("CORECLR_ENABLE_PROFILING", true)]
    [InlineData("CORECLR_PROFILER", true)]
    [InlineData("CORECLR_PROFILER_PATH_64", true)]
    [InlineData("CODE_COVERAGE_PIPE_PATH", true)]
    [InlineData("MicrosoftInstrumentationEngine_ConfigPath64_VanguardInstrumentationProfiler", true)]
    [InlineData("PATH", false)]
    [InlineData("DOTNET_ENVIRONMENT", false)]
    [InlineData("TESTCONTAINERS_HOST_OVERRIDE", false)]
    [InlineData("PRISM_RAG_TEST_MODULES", false)]
    public void Only_the_collectors_variables__are_taken_out(string name, bool expected) =>
        CoverageSession.IsCollectorVariable(name).Should().Be(expected);

    [Fact]
    public void A_process_started_afterwards__inherits_no_collector()
    {
        Environment.SetEnvironmentVariable("CODE_COVERAGE_PROBE", "1");
        Environment.SetEnvironmentVariable("PRISM_RAG_COVERAGE_PROBE", "1");
        try
        {
            CoverageSession.KeepToThisProcess();

            var inherited = new System.Diagnostics.ProcessStartInfo("dotnet").Environment.Keys;

            inherited.Should().NotContain(name => CoverageSession.IsCollectorVariable(name));
            inherited.Should().Contain("PRISM_RAG_COVERAGE_PROBE");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PRISM_RAG_COVERAGE_PROBE", null);
        }
    }
}
