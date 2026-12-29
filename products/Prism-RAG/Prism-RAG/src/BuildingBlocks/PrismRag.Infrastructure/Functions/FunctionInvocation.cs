using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Functions;

namespace PrismRag.Infrastructure.Functions;

/// <summary>The functions of every loaded plugin, by identifier and version (C4.5).</summary>
public sealed class FunctionCatalogue : IFunctionCatalogue
{
    private readonly Dictionary<(string Id, int Version), IKnowledgeFunction> _byReference;

    /// <summary>Creates the catalogue over the functions the plugins registered.</summary>
    /// <param name="functions">The functions.</param>
    public FunctionCatalogue(IEnumerable<IKnowledgeFunction> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        Functions = [.. functions.OrderBy(function => function.Descriptor.Id, StringComparer.Ordinal).ThenBy(function => function.Descriptor.Version)];
        _byReference = Functions.GroupBy(function => (function.Descriptor.Id, function.Descriptor.Version)).ToDictionary(group => group.Key, group => group.Last());
    }

    /// <inheritdoc />
    public IReadOnlyList<IKnowledgeFunction> Functions { get; }

    /// <inheritdoc />
    public IKnowledgeFunction? Find(string id, int version) => _byReference.GetValueOrDefault((id, version));

    /// <summary>A function by its reference, <c>id@version</c>, or null.</summary>
    /// <param name="reference">The reference.</param>
    public IKnowledgeFunction? Find(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var at = reference.AsSpan().LastIndexOf('@');
        return at > 0 && int.TryParse(reference.AsSpan(at + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
            ? Find(reference[..at], version)
            : null;
    }
}

/// <summary>A function failed its step: unknown, an input or output outside its schema, or out of time.</summary>
public sealed class FunctionFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public FunctionFailedException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What went wrong.</param>
    public FunctionFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public FunctionFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Calls a function (L06, section 4.2): its input checked against its input schema, its time limit applied, and its
/// output checked against its output schema. Both checks run in every environment: an output its schema does not allow
/// is a defect of the function, and fails its step.
/// </summary>
public sealed class FunctionInvoker(IFunctionCatalogue catalogue)
{
    /// <summary>Calls the function a reference names.</summary>
    /// <param name="reference">The reference, <c>id@version</c>.</param>
    /// <param name="input">The input.</param>
    /// <param name="context">The context.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async ValueTask<JsonNode?> InvokeAsync(string reference, JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(context);
        var function = (catalogue is FunctionCatalogue known ? known.Find(reference) : Parse(reference) is { } parsed ? catalogue.Find(parsed.Id, parsed.Version) : null)
            ?? throw new FunctionFailedException($"No function '{reference}' is in this deployment's catalogue.");
        Check(function.Descriptor.InputSchema, input, reference, "input");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(function.Descriptor.Timeout);
        JsonNode? output;
        try
        {
            output = await function.InvokeAsync(input, context, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new FunctionFailedException($"The function '{reference}' did not return within {function.Descriptor.Timeout.TotalSeconds} s.", exception);
        }

        Check(function.Descriptor.OutputSchema, output, reference, "output");
        return output;
    }

    private static void Check(JsonSchemaDocument schema, JsonNode? value, string reference, string what)
    {
        var faults = JsonSchemaChecker.Check(schema.Root, JsonSerializer.SerializeToElement(value));
        if (faults.Count > 0)
        {
            throw new FunctionFailedException($"The {what} of '{reference}' does not meet its schema: {string.Join(" ", faults)}");
        }
    }

    private static (string Id, int Version)? Parse(string reference)
    {
        var at = reference.AsSpan().LastIndexOf('@');
        return at > 0 && int.TryParse(reference.AsSpan(at + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version) ? (reference[..at], version) : null;
    }
}

/// <summary>Registers the function catalogue and the invoker.</summary>
public static class FunctionServiceCollectionExtensions
{
    /// <summary>Registers the function catalogue over the plugins' functions, and the invoker.</summary>
    /// <param name="services">The services.</param>
    public static IServiceCollection AddPrismRagFunctions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IFunctionCatalogue, FunctionCatalogue>();
        services.TryAddSingleton<FunctionInvoker>();
        return services;
    }
}
