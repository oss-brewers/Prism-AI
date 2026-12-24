using Microsoft.ML.OnnxRuntime;

namespace LayoutSpike;

/// <summary>Prints the inputs, outputs and metadata of every ONNX model under a folder.</summary>
public static class Inspect
{
    public static int Run(Options options)
    {
        var root = options.Require("models");
        foreach (var path in Directory.EnumerateFiles(root, "*.onnx", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            using var session = new InferenceSession(path);
            Console.WriteLine($"== {Path.GetRelativePath(root, path)}");
            foreach (var (name, meta) in session.InputMetadata)
            {
                Console.WriteLine($"   in  {name}: {meta.ElementDataType} [{string.Join(',', meta.Dimensions)}] ({string.Join(',', meta.SymbolicDimensions)})");
            }

            foreach (var (name, meta) in session.OutputMetadata)
            {
                Console.WriteLine($"   out {name}: {meta.ElementDataType} [{string.Join(',', meta.Dimensions)}] ({string.Join(',', meta.SymbolicDimensions)})");
            }

            var model = session.ModelMetadata;
            Console.WriteLine($"   producer {model.ProducerName} {model.Version}; graph {model.GraphName}");
            foreach (var (key, value) in model.CustomMetadataMap)
            {
                var shown = value.Length > 160 ? value[..160].ReplaceLineEndings("\\n") + $"… ({value.Length} chars)" : value.ReplaceLineEndings("\\n");
                Console.WriteLine($"   meta {key} = {shown}");
            }
        }

        return 0;
    }
}
