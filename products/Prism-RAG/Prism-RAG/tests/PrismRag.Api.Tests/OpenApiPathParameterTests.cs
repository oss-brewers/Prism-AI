using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismRag.Api.Tests;

/// <summary>
/// The committed description declares every parameter its paths name (C7.4): the client generators refuse a description
/// that does not, as the Python client's did for the grant routes, whose handler reads the resource from the route values.
/// </summary>
[Trait("Category", "Unit")]
public sealed partial class OpenApiPathParameterTests
{
    [Fact]
    public void Every_parameter_a_path_names__is_declared_by_each_of_its_operations()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PrismRag.slnx")))
        {
            root = root.Parent;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!.FullName, "openapi", "v1.json")));
        var undeclared = new List<string>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            var named = Parameter().Matches(path.Name).Select(match => match.Groups[1].Value).ToList();
            var shared = Declared(path.Value);
            foreach (var operation in path.Value.EnumerateObject().Where(item => item.Value.ValueKind == JsonValueKind.Object && item.Name != "parameters"))
            {
                var declared = shared.Concat(Declared(operation.Value)).ToHashSet(StringComparer.Ordinal);
                undeclared.AddRange(named.Where(name => !declared.Contains(name)).Select(name => $"{operation.Name.ToUpperInvariant()} {path.Name}: {name}"));
            }
        }

        undeclared.Should().BeEmpty("a path parameter must be declared in the path or the operation");
    }

    private static IEnumerable<string> Declared(JsonElement item) =>
        item.TryGetProperty("parameters", out var parameters)
            ? parameters.EnumerateArray().Where(parameter => parameter.TryGetProperty("in", out var place) && place.GetString() == "path").Select(parameter => parameter.GetProperty("name").GetString()!)
            : [];

    [GeneratedRegex(@"\{([^}]+)\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Parameter();
}
