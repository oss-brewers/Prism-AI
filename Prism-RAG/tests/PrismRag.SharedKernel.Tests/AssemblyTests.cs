using System.Reflection;

namespace PrismRag.SharedKernel.Tests;

/// <summary>
/// Placeholder that proves the test pipeline end to end: the project reference resolves, the runner
/// discovers the test and coverage is collected. WP-0.3 replaces it with the shared kernel's tests.
/// </summary>
public class AssemblyTests
{
    [Fact]
    public void SharedKernel_assembly__when_loaded_by_name__is_the_project_under_test()
    {
        var assembly = Assembly.Load("PrismRag.SharedKernel");

        assembly.GetName().Name.Should().Be("PrismRag.SharedKernel");
    }
}
