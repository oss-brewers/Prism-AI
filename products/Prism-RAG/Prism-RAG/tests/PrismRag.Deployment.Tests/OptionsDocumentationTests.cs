using System.ComponentModel.DataAnnotations;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// The documentation of the configuration options (WP-9.12; product E0-8): every key of the options catalogue, which is
/// built from the hosts' code, has an entry in <c>docs/reference/options.md</c> with the values it takes, its default and a
/// description from its documentation comment, and an option without a description fails the build. With
/// <c>PRISM_RAG_UPDATE_DOCS=1</c> the test writes the page instead of comparing it.
/// </summary>
public sealed class OptionsDocumentationTests
{
    private static string PagePath()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found."), "docs", "reference", "options.md");
    }

    [Fact]
    public void Every_option__has_a_description__or_the_build_fails()
    {
        var undocumented = OptionsDocumentation.Describe(OptionsCatalogue.Current).Where(option => option.Description.Length == 0).Select(option => option.Key).ToList();

        undocumented.Should().BeEmpty("every option is documented: give the property or constant that reads each of these a <summary>: {0}", string.Join(", ", undocumented));
    }

    [Fact]
    public void Every_option__has_an_entry_with_its_values_and_default()
    {
        var options = OptionsDocumentation.Describe(OptionsCatalogue.Current);

        options.Select(option => option.Key).Should().Equal(OptionsCatalogue.Current.Entries.Select(entry => entry.Key));
        options.Should().OnlyContain(option => option.Values.Length > 0 && option.Default.Length > 0);
        options.Single(option => option.Key == "Prism:Rag:Jobs:Queues:*:Concurrency").Values.Should().Be("a whole number");
        options.Single(option => option.Key == "Prism:Rag:Database:Port").Default.Should().Be("`5432`");
    }

    [Fact]
    public void The_reference_page__is_the_one_the_code_gives()
    {
        var page = OptionsDocumentation.Render(OptionsDocumentation.Describe(OptionsCatalogue.Current));
        var path = PagePath();
        if (Environment.GetEnvironmentVariable("PRISM_RAG_UPDATE_DOCS") == "1")
        {
            File.WriteAllText(path, page);
        }

        foreach (var entry in OptionsCatalogue.Current.Entries)
        {
            page.Should().Contain($"| `{entry.Key}` |", "the reference covers {0}", entry.Key);
        }

        File.Exists(path).Should().BeTrue("docs/reference/options.md is generated: run this test with PRISM_RAG_UPDATE_DOCS=1 to write it");
        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(page, "docs/reference/options.md is generated: run this test with PRISM_RAG_UPDATE_DOCS=1 to write it again");
    }

    [Fact]
    public void An_options_type__is_documented_from_its_properties__their_attributes_and_their_defaults()
    {
        var catalogue = OptionsCatalogue.Build([typeof(SampleOptions).Assembly]);
        var options = OptionsDocumentation.Describe(catalogue).Where(option => option.Key.StartsWith(SampleOptions.Section, StringComparison.Ordinal)).ToDictionary(option => option.Key);

        options[$"{SampleOptions.Section}:Attempts"].Should().Be(new OptionDocumentation($"{SampleOptions.Section}:Attempts", "a whole number, 1 to 10", "`3`", "How many times a call is tried, the first included."));
        options[$"{SampleOptions.Section}:Timeout"].Default.Should().Be("`00:00:30`");
        options[$"{SampleOptions.Section}:Mode"].Values.Should().Be("one of `Fast`, `Careful`");
        options[$"{SampleOptions.Section}:Hosts:*"].Values.Should().Be("a list of text");
        options[$"{SampleOptions.Section}:Hosts:*"].Default.Should().Be("`localhost`");
        options[$"{SampleOptions.Section}:Endpoints:*:Weight"].Default.Should().Be("`1`");
        options[$"{SampleOptions.Section}:Undocumented"].Description.Should().BeEmpty("it has no summary, which the build refuses");
    }
}

/// <summary>An options type for the documentation's own test.</summary>
public sealed class SampleOptions
{
    /// <summary>Its section.</summary>
    public const string Section = "Prism:Rag:DocumentationSample";

    /// <summary>How many times a call is tried, the first included.</summary>
    [Range(1, 10)]
    public int Attempts { get; set; } = 3;

    /// <summary>How long a call may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How calls are made.</summary>
    public SampleMode Mode { get; set; }

    /// <summary>The hosts called.</summary>
    public IList<string> Hosts { get; } = ["localhost"];

    /// <summary>The endpoints, by name.</summary>
    public IDictionary<string, SampleEndpoint> Endpoints { get; } = new Dictionary<string, SampleEndpoint>();

    // No documentation comment, on purpose.
    public string? Undocumented { get; set; }
}

/// <summary>How the sample calls.</summary>
public enum SampleMode
{
    /// <summary>Quickly.</summary>
    Fast,

    /// <summary>With care.</summary>
    Careful,
}

/// <summary>An endpoint of the sample.</summary>
public sealed class SampleEndpoint
{
    /// <summary>Its share of the calls.</summary>
    public int Weight { get; set; } = 1;
}
