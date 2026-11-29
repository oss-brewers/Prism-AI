using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>A recognised line: its text and the mean confidence of its characters.</summary>
/// <param name="Text">The text.</param>
/// <param name="Confidence">The mean probability of the characters kept, from 0 to 1; 0 for an empty line.</param>
public readonly record struct RecognisedText(string Text, double Confidence);

/// <summary>
/// Step 4 for scanned regions, text recognition: line images of a fixed height, batched by width, give a character
/// distribution per time step, which <see cref="CtcDecoder"/> reads with the pack's dictionary.
/// </summary>
public sealed class TextRecognizer : IDisposable
{
    /// <summary>The height of a line image.</summary>
    public const int LineHeight = 48;

    /// <summary>The widest line image.</summary>
    public const int MaximumWidth = 3200;

    private readonly InferenceSessionPool<InferenceSession> _sessions;
    private readonly IReadOnlyList<string> _characters;
    private readonly int _batchSize;

    /// <summary>Creates the recogniser over the sessions of a recognition model and its characters, blank first.</summary>
    public TextRecognizer(InferenceSessionPool<InferenceSession> sessions, IReadOnlyList<string> characters, int batchSize)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(characters);
        _sessions = sessions;
        _characters = characters;
        _batchSize = Math.Max(1, batchSize);
    }

    /// <summary>Reads the lines, which are cut out level; the results are in the order of the lines.</summary>
    public async Task<IReadOnlyList<RecognisedText>> RecogniseAsync(IReadOnlyList<SKBitmap> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var results = new RecognisedText[lines.Count];

        // Lines of a like shape share a batch, so that little of it is padding.
        var order = Enumerable.Range(0, lines.Count).OrderBy(index => lines[index].Width / (double)lines[index].Height).ToArray();
        for (var start = 0; start < order.Length; start += _batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = order.AsMemory(start, Math.Min(_batchSize, order.Length - start));
            var widths = batch.ToArray().Select(index => WidthOf(lines[index])).ToArray();
            var input = new DenseTensor<float>([batch.Length, 3, LineHeight, Math.Max(32, widths.Max())]);
            for (var i = 0; i < batch.Length; i++)
            {
                using var resized = ImageOps.Resize(lines[batch.Span[i]], widths[i], LineHeight);
                ImageOps.Fill(input, i, resized, PixelNormalisation.Symmetric);
            }

            using var lease = await _sessions.LeaseAsync(cancellationToken).ConfigureAwait(false);
            using var outputs = lease.Session.Run([NamedOnnxValue.CreateFromTensor(lease.Session.InputMetadata.Keys.First(), input)]);
            var tensor = (DenseTensor<float>)outputs[0].AsTensor<float>();
            var steps = tensor.Dimensions[1];
            var classes = tensor.Dimensions[2];
            for (var i = 0; i < batch.Length; i++)
            {
                results[batch.Span[i]] = CtcDecoder.Decode(tensor.Buffer.Span.Slice(i * steps * classes, steps * classes), classes, _characters);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public void Dispose() => _sessions.Dispose();

    private static int WidthOf(SKBitmap line) => Math.Clamp((int)Math.Ceiling(LineHeight * line.Width / (double)line.Height), 8, MaximumWidth);
}

/// <summary>Greedy decoding of a connectionist temporal classification: the best class per step, repeats and blanks collapsed.</summary>
public static class CtcDecoder
{
    /// <summary>
    /// The text of the steps, each a row of class scores: the best class of each step, with a class repeated in the next step
    /// kept once and the blank (class 0) dropped; the confidence is the mean score of the characters kept.
    /// </summary>
    public static RecognisedText Decode(ReadOnlySpan<float> scores, int classes, IReadOnlyList<string> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentOutOfRangeException.ThrowIfLessThan(classes, 1);
        var text = new StringBuilder();
        var previous = 0;
        double confidence = 0;
        var kept = 0;
        for (var step = 0; step < scores.Length / classes; step++)
        {
            var row = scores.Slice(step * classes, classes);
            var best = 0;
            var bestValue = row[0];
            for (var c = 1; c < classes; c++)
            {
                if (row[c] > bestValue)
                {
                    bestValue = row[c];
                    best = c;
                }
            }

            if (best != 0 && best != previous && best < characters.Count)
            {
                text.Append(characters[best]);
                confidence += bestValue;
                kept++;
            }

            previous = best;
        }

        return new RecognisedText(text.ToString(), kept == 0 ? 0 : confidence / kept);
    }
}

/// <summary>The characters of a recognition model: the blank, the dictionary, and the space the models add after it.</summary>
public static class RecognitionDictionary
{
    /// <summary>
    /// The characters for a model with the number of classes, from a dictionary file (one character a line), the model's
    /// configuration file (the list under <c>character_dict</c>), or the dictionary the model file carries.
    /// </summary>
    /// <exception cref="ModelPackException">The dictionary does not fit the model: it needs exactly two classes fewer.</exception>
    public static IReadOnlyList<string> Characters(IReadOnlyList<string> dictionary, int classes, string model)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        return dictionary.Count + 2 == classes
            ? ["", .. dictionary, " "]
            : throw new ModelPackException($"The dictionary of {model} has {dictionary.Count} entries, but the model has {classes} classes; the blank and the space make two more.");
    }

    /// <summary>Reads a dictionary: a configuration file when it ends in .yml, else one character a line.</summary>
    public static IReadOnlyList<string> Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
            ? FromConfiguration(File.ReadLines(path))
            : [.. File.ReadAllLines(path)];
    }

    /// <summary>The dictionary a model file carries in its metadata under <c>character</c>, one character a line.</summary>
    public static IReadOnlyList<string> FromMetadata(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var entries = value.Split('\n');
        return entries.Length > 0 && entries[^1].Length == 0 ? entries[..^1] : entries;
    }

    /// <summary>
    /// The list under <c>character_dict</c> of a publisher's configuration file, each entry quoted with single or double
    /// quotes or bare. Nothing else of the file is read.
    /// </summary>
    public static IReadOnlyList<string> FromConfiguration(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var entries = new List<string>();
        var inside = false;
        foreach (var line in lines)
        {
            if (!inside)
            {
                inside = line.TrimEnd() == "  character_dict:";
                continue;
            }

            if (!line.StartsWith("  - ", StringComparison.Ordinal))
            {
                break;
            }

            var value = line[4..];
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            {
                value = value[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }
            else if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = JsonSerializer.Deserialize<string>(value) ?? string.Empty;
            }

            entries.Add(value);
        }

        return entries;
    }
}
