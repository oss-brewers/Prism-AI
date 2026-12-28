using System.Text.Json;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>The API version the build embeds as the one it was tested against (L06, section 8) is the version of Prism-RAG's published description.</summary>
public sealed class ContextApiVersionTests
{
    [Fact]
    public void The_embedded_version_is_the_descriptions()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "products", "Prism-RAG", "Prism-RAG", "openapi", "v1.json")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the suite's repository");
        using var description = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "products", "Prism-RAG", "Prism-RAG", "openapi", "v1.json")));
        ContextPlaneOptions.BuiltAgainst.Should().Be(description.RootElement.GetProperty("info").GetProperty("version").GetString());
        new ContextPlaneOptions().Supports("1.4.2").Should().BeTrue();
        new ContextPlaneOptions().Supports("2.0.0").Should().BeFalse();
        new ContextPlaneOptions().Supports(null).Should().BeFalse();
    }
}
