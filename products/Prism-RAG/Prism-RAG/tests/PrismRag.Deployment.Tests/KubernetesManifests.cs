using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace PrismRag.Deployment.Tests;

/// <summary>One YAML document of <c>deploy/kubernetes</c>: the file it is in, relative to that folder, and its content.</summary>
/// <param name="File">The file, such as <c>base/api.yaml</c>.</param>
/// <param name="Content">The document, as nested dictionaries and lists.</param>
public sealed record ManifestDocument(string File, Dictionary<object, object?> Content)
{
    public string? Kind => Content.GetValueOrDefault("kind") as string;

    public string? Name => Node.Path(Content, "metadata", "name") as string;
}

/// <summary>The YAML of <c>deploy/kubernetes</c>, as written: the base, the components and the overlays.</summary>
public static class KubernetesManifests
{
    /// <summary>The folder <c>deploy/kubernetes</c> of this source tree.</summary>
    public static string Root { get; } = Path.Combine(Repository.SolutionRoot, "deploy", "kubernetes");

    /// <summary>Every document of every YAML file.</summary>
    public static IReadOnlyList<ManifestDocument> All { get; } = Load();

    /// <summary>The files a kustomization lays over resources as patches, such as <c>overlays/local/resources.yaml</c>.</summary>
    public static IReadOnlySet<string> PatchFiles { get; } = All
        .Where(document => document.File.EndsWith("kustomization.yaml", StringComparison.Ordinal))
        .SelectMany(kustomization => Node.List(kustomization.Content, "patches")
            .Select(patch => Node.Text(patch, "path"))
            .OfType<string>()
            .Select(path => $"{System.IO.Path.GetDirectoryName(kustomization.File)!.Replace('\\', '/')}/{path}"))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>The whole resources: neither kustomizations nor patches.</summary>
    public static IEnumerable<ManifestDocument> Resources =>
        All.Where(document => !document.File.EndsWith("kustomization.yaml", StringComparison.Ordinal) && !PatchFiles.Contains(document.File));

    /// <summary>The documents of one folder, such as <c>base</c> or <c>overlays/local</c>.</summary>
    public static IEnumerable<ManifestDocument> In(string folder) =>
        All.Where(document => document.File.StartsWith(folder + "/", StringComparison.Ordinal));

    /// <summary>The containers and init containers of a workload's pod template (a Deployment's or a Job's).</summary>
    public static IEnumerable<(string Kind, Dictionary<object, object?> Container)> Containers(ManifestDocument workload)
    {
        var pod = Node.Path(workload.Content, "spec", "template", "spec") as Dictionary<object, object?>;
        foreach (var kind in new[] { "initContainers", "containers" })
        {
            foreach (var container in Node.List(pod, kind).OfType<Dictionary<object, object?>>())
            {
                yield return (kind, container);
            }
        }
    }

    private static List<ManifestDocument> Load()
    {
        // A repeated key is refused: kubectl refuses it too, where a lenient reader would keep the last value (C7.3).
        var deserializer = new DeserializerBuilder().WithDuplicateKeyChecking().Build();
        var documents = new List<ManifestDocument>();
        foreach (var path in Directory.EnumerateFiles(Root, "*.yaml", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            using var reader = new StringReader(File.ReadAllText(path));
            var parser = new Parser(reader);
            parser.Consume<StreamStart>();
            while (parser.Accept<DocumentStart>(out _))
            {
                if (deserializer.Deserialize<Dictionary<object, object?>>(parser) is { } content)
                {
                    documents.Add(new ManifestDocument(Path.GetRelativePath(Root, path).Replace('\\', '/'), content));
                }
            }
        }

        return documents;
    }
}

/// <summary>Reading nested YAML nodes.</summary>
public static class Node
{
    /// <summary>The node at a path of keys, or null.</summary>
    public static object? Path(object? node, params string[] keys)
    {
        foreach (var key in keys)
        {
            node = node is Dictionary<object, object?> map ? map.GetValueOrDefault(key) : null;
        }

        return node;
    }

    /// <summary>The list at a key, or an empty one.</summary>
    public static IReadOnlyList<object?> List(object? node, params string[] keys) => Path(node, keys) as List<object?> ?? [];

    /// <summary>The text at a path, or null.</summary>
    public static string? Text(object? node, params string[] keys) => Path(node, keys)?.ToString();
}
