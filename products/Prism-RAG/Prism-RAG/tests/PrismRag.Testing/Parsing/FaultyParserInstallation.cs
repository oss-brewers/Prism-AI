using System.Security.Cryptography;

namespace PrismRag.Testing.Parsing;

/// <summary>
/// The faulty parser of <c>tests/fixtures/PrismRag.Fixtures.FaultyParser</c>, installed in a dynamic plugin folder of its
/// own, with the settings that load it in a host and, through that host, in the parser host. A test project copies the
/// fixture's assembly to <c>fixtures/</c> in its output and references <c>PrismRag.ParserHost</c>, whose assembly then lies
/// next to its own.
/// </summary>
public sealed class FaultyParserInstallation : IDisposable
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "fixture.faulty-parser";

    /// <summary>The id of the parser.</summary>
    public const string ParserId = "fixture.faulty";

    /// <summary>The file of the fixture's assembly.</summary>
    public const string AssemblyFile = "PrismRag.Fixtures.FaultyParser.dll";

    private FaultyParserInstallation(string directory, string hash)
    {
        Directory = directory;
        Hash = hash;
    }

    /// <summary>The dynamic plugin folder.</summary>
    public string Directory { get; }

    /// <summary>The SHA-256 of the assembly, as the allow-list takes it.</summary>
    public string Hash { get; }

    /// <summary>The parser host's assembly, next to the test's.</summary>
    public static string ParserHostAssembly => Path.Combine(AppContext.BaseDirectory, "PrismRag.ParserHost.dll");

    /// <summary>Installs the fixture in a new folder.</summary>
    public static FaultyParserInstallation Install()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "fixtures", AssemblyFile);
        var root = System.IO.Directory.CreateTempSubdirectory("prismrag-faulty-").FullName;
        var folder = System.IO.Directory.CreateDirectory(Path.Combine(root, PluginId)).FullName;
        File.Copy(source, Path.Combine(folder, AssemblyFile));
        File.WriteAllText(Path.Combine(folder, "plugin.json"), $$"""{"id":"{{PluginId}}","assembly":"{{AssemblyFile}}"}""");
        return new FaultyParserInstallation(root, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(source))));
    }

    /// <summary>The settings that enable the plugin, at the given place of the enabled list, from the folder.</summary>
    public IReadOnlyDictionary<string, string?> Settings(int enabledIndex = 0) => new Dictionary<string, string?>
    {
        [$"Prism:Rag:Plugins:Load:Enabled:{enabledIndex}"] = PluginId,
        ["Prism:Rag:Plugins:Load:DynamicDirectory"] = Directory,
        ["Prism:Rag:Plugins:Load:AllowList:0"] = Hash,
    };

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A process that loaded the assembly may hold it a little longer; the folder is temporary.
        }
    }
}
