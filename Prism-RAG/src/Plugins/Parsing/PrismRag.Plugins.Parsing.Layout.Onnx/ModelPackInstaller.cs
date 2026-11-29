using System.Security.Cryptography;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>What the installer did with one file of a pack.</summary>
public enum ModelFileAction
{
    /// <summary>It was there with its checksum already.</summary>
    Kept = 0,

    /// <summary>It was downloaded from its source.</summary>
    Downloaded = 1,

    /// <summary>It was copied from an offline bundle.</summary>
    Copied = 2,
}

/// <summary>
/// Installs a model pack into a models folder (design document 05, section 6.3): every file of the manifest, from its
/// source or from an offline bundle (a folder that holds the files at their paths), each checked against its SHA-256 before
/// it takes its place, so that an interrupted or tampered download leaves nothing behind; a file already there with its
/// checksum is kept. The manifest is written last, as <c>manifest.json</c> in the pack's folder.
/// </summary>
/// <param name="http">Sends the downloads. Every source is a fixed revision of a public file whose checksum the manifest holds.</param>
public sealed class ModelPackInstaller(HttpMessageInvoker http)
{
    /// <summary>Installs a pack.</summary>
    /// <param name="manifest">The pack.</param>
    /// <param name="modelsDirectory">The models folder.</param>
    /// <param name="bundle">An offline bundle to copy the files from instead of downloading them, or null.</param>
    /// <param name="progress">Told of each file as it is done.</param>
    /// <param name="cancellationToken">Stops the installation; the files done so far stay.</param>
    /// <exception cref="ModelPackException">A file cannot be had, or does not have its checksum.</exception>
    public async Task<IReadOnlyList<(ModelFileEntry File, ModelFileAction Action)>> InstallAsync(ModelPackManifest manifest, string modelsDirectory, string? bundle, IProgress<(ModelFileEntry File, ModelFileAction Action)>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(modelsDirectory);
        var problems = manifest.Problems();
        if (problems.Count > 0)
        {
            throw new ModelPackException($"The manifest of '{manifest.Id}' is not valid: {string.Join(" ", problems)}");
        }

        var directory = Directory.CreateDirectory(ModelPackLoader.DirectoryOf(modelsDirectory, manifest.Id)).FullName;
        var done = new List<(ModelFileEntry, ModelFileAction)>();
        foreach (var file in manifest.Files().DistinctBy(file => file.File, StringComparer.Ordinal))
        {
            var target = ModelPackLoader.PathOf(directory, file);
            ModelFileAction action;
            if (await ModelPackLoader.StateOfAsync(target, file.Sha256, cancellationToken).ConfigureAwait(false) == ModelFileState.Verified)
            {
                action = ModelFileAction.Kept;
            }
            else if (bundle is not null)
            {
                var source = ModelPackLoader.PathOf(bundle, file);
                if (!File.Exists(source))
                {
                    throw new ModelPackException($"The bundle '{bundle}' has no file '{file.File}'.");
                }

                var stream = File.OpenRead(source);
                await using (stream.ConfigureAwait(false))
                {
                    await PlaceAsync(stream, target, file, cancellationToken).ConfigureAwait(false);
                }

                action = ModelFileAction.Copied;
            }
            else
            {
                await DownloadAsync(file, target, cancellationToken).ConfigureAwait(false);
                action = ModelFileAction.Downloaded;
            }

            done.Add((file, action));
            progress?.Report((file, action));
        }

        var manifestPath = Path.Combine(directory, ModelPackManifest.FileName);
        var written = File.Create(manifestPath);
        await using (written.ConfigureAwait(false))
        {
            manifest.Write(written);
        }

        return done;
    }

    private static async Task PlaceAsync(Stream content, string target, ModelFileEntry file, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var partial = target + ".partial";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            await using (output.ConfigureAwait(false))
            {
                var buffer = new byte[1 << 20];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ModelPackException($"The file '{file.File}' has the SHA-256 {actual}, and the manifest says {file.Sha256.ToLowerInvariantSafe()}. It was not installed.");
            }

            File.Move(partial, target, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private async Task DownloadAsync(ModelFileEntry file, string target, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(file.Source));
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ModelPackException($"The file '{file.File}' could not be downloaded from {file.Source}: {exception.Message}", exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new ModelPackException($"The file '{file.File}' could not be downloaded from {file.Source}: the server answered {(int)response.StatusCode}.");
            }

            var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                await PlaceAsync(content, target, file, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
