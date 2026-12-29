using System.Text.RegularExpressions;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// The images of Prism-RAG (L11, section 7; C7.3), as the deployment assets name them: <c>prism-rag</c> (the API host,
/// which takes the background roles as well when it is given them), <c>prism-rag-parser</c> (the worker host with the
/// parser host and its native libraries), <c>prism-rag-migrator</c>, and <c>prism-rag-cli</c> for the one-off jobs of the
/// layout model pack, each under the registry and namespace of the published images.
/// </summary>
public static partial class DeploymentImages
{
    /// <summary>The registry and namespace the assets take their images from unless an operator names another.</summary>
    public const string Prefix = "ghcr.io/oss-brewers";

    /// <summary>The API host's image.</summary>
    public const string Api = "prism-rag";

    /// <summary>The worker host's image, with the parser host.</summary>
    public const string Parser = "prism-rag-parser";

    /// <summary>The migrator's image.</summary>
    public const string Migrator = "prism-rag-migrator";

    /// <summary>The command-line tool's image.</summary>
    public const string Cli = "prism-rag-cli";

    /// <summary>Every image of Prism-RAG.</summary>
    public static IReadOnlyList<string> Names { get; } = [Api, Parser, Migrator, Cli];

    /// <summary>Whether an image reference, with or without its registry, tag or digest, is one of Prism-RAG's.</summary>
    public static bool IsPrismRag(string? image) => image is not null && NameOf(image) is not null;

    /// <summary>The name of a Prism-RAG image a reference points at, such as <c>prism-rag-parser</c>; null for any other image.</summary>
    public static string? NameOf(string image)
    {
        var match = Reference().Match(image);
        return match.Success ? match.Groups["name"].Value : null;
    }

    /// <summary>The image a Kubernetes manifest names before its kustomization sets the tag: the prefix and the name.</summary>
    public static string Qualified(string name) => $"{Prefix}/{name}";

    // A repository whose last segment is one of the names, optionally after a registry, an interpolated prefix or both, and
    // optionally followed by a tag (literal or interpolated) or a digest.
    [GeneratedRegex(@"^(?:.*/)?(?<name>prism-rag(?:-parser|-migrator|-cli)?)(?::[^@/]+)?(?:@sha256:[0-9a-f]{64})?$")]
    private static partial Regex Reference();
}
