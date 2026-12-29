using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;

namespace PrismRag.Testing.Models;

// The model references and resolver the platform's Models module had (C3.7: the module's contracts are deleted), kept
// for the tests' fakes: IScriptedModelResolver implements the knowledge side's IModelResolver and IDocumentModels over
// members a fake writes by reference, as the module's resolver did before Prism Gateway replaced it (C2.1).

/// <summary>
/// A model of a provider instance, written <c>model@instance@provider</c>, such as <c>gpt-4o@main@openai</c>. The
/// instance and the provider never hold an <c>@</c>; the model may hold <c>@</c> and <c>/</c>, so a reference is
/// split from the right.
/// </summary>
/// <param name="Model">The name the provider knows the model by.</param>
/// <param name="Instance">The name of the provider instance in its workspace.</param>
/// <param name="Provider">The id of the provider, such as <c>openai</c>.</param>
public readonly record struct ModelRef(string Model, string Instance, string Provider)
{
    /// <summary>
    /// The provider part of a model group's reference (FR-MOD-013): a group is written <c>name@workspace@group</c>, so
    /// that it is accepted wherever a model reference is. No provider plugin may take this id.
    /// </summary>
    public const string GroupProvider = "group";

    /// <summary>The instance part of a model group's reference: a group belongs to the workspace, not to an instance.</summary>
    public const string GroupInstance = "workspace";

    private const char Separator = '@';

    /// <summary>True when the reference names a model group of the workspace rather than a model of an instance.</summary>
    public bool IsGroup => Provider == GroupProvider && Instance == GroupInstance;

    /// <summary>The reference of the workspace's model group of the name given, <c>name@workspace@group</c>.</summary>
    public static ModelRef ForGroup(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ModelRef(name, GroupInstance, GroupProvider);
    }

    /// <summary>Reads a reference, and fails when it is not of the form <c>model@instance@provider</c>.</summary>
    /// <exception cref="FormatException">The text is not a model reference.</exception>
    public static ModelRef Parse(string text) =>
        TryParse(text, out var reference)
            ? reference
            : throw new FormatException($"'{text}' is not a model reference. Write it as model@instance@provider, such as gpt-4o@main@openai.");

    /// <summary>Reads a reference of the form <c>model@instance@provider</c>.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out ModelRef reference)
    {
        reference = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var providerAt = text.LastIndexOf(Separator, StringComparison.Ordinal);
        if (providerAt <= 0)
        {
            return false;
        }

        var instanceAt = text.LastIndexOf(Separator, providerAt - 1, StringComparison.Ordinal);
        if (instanceAt <= 0)
        {
            return false;
        }

        var model = text[..instanceAt];
        var instance = text[(instanceAt + 1)..providerAt];
        var provider = text[(providerAt + 1)..];
        if (!IsPart(model) || !IsPart(instance) || !IsPart(provider))
        {
            return false;
        }

        reference = new ModelRef(model, instance, provider);
        return true;
    }

    /// <summary>The reference as it is written, <c>model@instance@provider</c>.</summary>
    public override string ToString() => $"{Model}{Separator}{Instance}{Separator}{Provider}";

    private static bool IsPart(string part) => part.Length > 0 && part.Trim().Length == part.Length;
}

/// <summary>
/// Turns a model reference into a client that is ready to use (design document 04, section 2). Every model call in the
/// product goes through it: no other code asks a provider plugin for a client.
/// </summary>
/// <remarks>
/// A reference is resolved in the workspace the work acts in. A model that is not named (null) is chosen by the
/// selection rules: the workspace's default for the capability, then the platform's, and otherwise the resolution fails
/// with <c>model.not_configured</c>. A failure is thrown as a <see cref="ModelResolutionException"/> that carries the
/// error. A client is for the operation at hand: get one for each operation rather than keeping it, because a changed
/// instance makes a new one. Disposing it does no harm and does not close the cached client beneath.
/// </remarks>
public interface IScriptedModelResolver : PrismRag.Abstractions.Models.IModelResolver, IDocumentModels
{
    /// <summary>A chat client for a model that can chat, or for the default chat model when none is named.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved or cannot chat.</exception>
    ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);

    /// <summary>An embedding generator for an embedding model, or for the default one when none is named.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved or cannot embed.</exception>
    ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);

    /// <summary>A reranker for a rerank model, or for the default one when none is named.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved or cannot rerank.</exception>
    ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);

    /// <summary>A transcriber for a speech-to-text model, or for the default one when none is named.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved or cannot transcribe.</exception>
    ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);

    /// <summary>A synthesiser for a text-to-speech model, or for the default one when none is named.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved or cannot speak.</exception>
    ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);

    /// <summary>A recogniser for a document recognition model, or for the default one when none is named.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved or cannot recognise documents.</exception>
    ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default);

    /// <summary>What a model is and can do, as the workspace sees it: the provider's listing, its presets and the workspace's overrides.</summary>
    /// <exception cref="ModelResolutionException">The model cannot be resolved.</exception>
    ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default);

    /// <summary>The model a feature uses for a capability when it names none: the workspace's default, then the platform's.</summary>
    /// <exception cref="ModelResolutionException">Neither is set (<c>model.not_configured</c>), or the capability has no default.</exception>
    ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default);


    // The knowledge side's interface (C1.2), over the members above until Prism Gateway's resolver replaces it (C2.1).
    // A target is the stored three-part reference or null; a route, a default kind and connection/model need the gateway.

    /// <inheritdoc />
    async ValueTask<IChatClient> PrismRag.Abstractions.Models.IModelResolver.ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken)
    {
        try
        {
            return await GetChatClientAsync(KnowledgeTargets.ToReference(target), use, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new ModelUnavailableException(exception.Error, exception);
        }
    }

    /// <inheritdoc />
    async ValueTask<IEmbeddingGenerator<string, Embedding<float>>> PrismRag.Abstractions.Models.IModelResolver.EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken)
    {
        try
        {
            return await GetEmbeddingGeneratorAsync(KnowledgeTargets.ToReference(target), use, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new ModelUnavailableException(exception.Error, exception);
        }
    }

    /// <inheritdoc />
    async ValueTask<IReranker> PrismRag.Abstractions.Models.IModelResolver.RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken)
    {
        try
        {
            return await GetRerankerAsync(KnowledgeTargets.ToReference(target), use, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new ModelUnavailableException(exception.Error, exception);
        }
    }

    /// <inheritdoc />
    async ValueTask<ModelFacts> PrismRag.Abstractions.Models.IModelResolver.DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken)
    {
        try
        {
            var reference = KnowledgeTargets.ToReference(target) ?? await ResolveDefaultAsync(KnowledgeTargets.Capability(target, kind), cancellationToken).ConfigureAwait(false);
            var descriptor = await DescribeAsync(reference, cancellationToken).ConfigureAwait(false);
            return new ModelFacts(reference.ToString(), kind, descriptor);
        }
        catch (ModelResolutionException exception)
        {
            throw new ModelUnavailableException(exception.Error, exception);
        }
    }

    /// <inheritdoc />
    async ValueTask<ISpeechToText> IDocumentModels.SpeechToTextAsync(ModelUse use, string? target, CancellationToken cancellationToken)
    {
        try
        {
            return await GetSpeechToTextAsync(KnowledgeTargets.ToReference(target), use, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new ModelUnavailableException(exception.Error, exception);
        }
    }

    /// <inheritdoc />
    async ValueTask<IDocumentOcr> IDocumentModels.DocumentOcrAsync(ModelUse use, string? target, CancellationToken cancellationToken)
    {
        try
        {
            return await GetDocumentOcrAsync(KnowledgeTargets.ToReference(target), use, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException exception)
        {
            throw new ModelUnavailableException(exception.Error, exception);
        }
    }
}

/// <summary>How the platform's resolver reads the knowledge side's model targets until Prism Gateway's resolver (C2.1).</summary>
public static class KnowledgeTargets
{
    /// <summary>The three-part reference of a target, or null for a default (null, <c>default:</c>, or a route).</summary>
    /// <param name="target">The target.</param>
    /// <exception cref="ModelUnavailableException">A <c>connection/model</c> target, which needs Prism Gateway.</exception>
    public static ModelRef? ToReference(string? target)
    {
        if (target is null || target.StartsWith("default:", StringComparison.Ordinal) || target.StartsWith("route:", StringComparison.Ordinal))
        {
            return null;
        }

        return ModelRef.TryParse(target, out var reference)
            ? reference
            : throw new ModelUnavailableException(Error.Unprocessable("model.target_unsupported", $"'{target}' is a model target this resolver cannot read: write model@instance@provider until models come from Prism Gateway."));
    }

    /// <summary>The capability a default target or a kind of model needs: <c>default:vision</c>, <c>default:speech</c> and <c>default:ocr</c> name theirs.</summary>
    /// <param name="target">The target, if any.</param>
    /// <param name="kind">The kind.</param>
    public static ModelCapabilities Capability(string? target, ModelKind kind) => target switch
    {
        "default:vision" => ModelCapabilities.Vision,
        "default:speech" => ModelCapabilities.SpeechToText,
        "default:ocr" => ModelCapabilities.DocumentOcr,
        _ => kind switch
        {
            ModelKind.Embedding => ModelCapabilities.Embedding,
            ModelKind.Rerank => ModelCapabilities.Rerank,
            _ => ModelCapabilities.Chat,
        },
    };
}

/// <summary>Thrown when a model cannot be resolved. The error says why, with a <c>model.</c> code of <see cref="ModelsErrorCodes"/>.</summary>
public sealed class ModelResolutionException : Exception
{
    /// <summary>A failure with no further detail.</summary>
    public ModelResolutionException()
        : this(Error.Unexpected(ModelsErrorCodes.ProviderUnavailable, "The model could not be resolved."))
    {
    }

    /// <summary>A failure with a message.</summary>
    public ModelResolutionException(string message)
        : this(Error.Unexpected(ModelsErrorCodes.ProviderUnavailable, message))
    {
    }

    /// <summary>A failure with a message and its cause.</summary>
    public ModelResolutionException(string message, Exception innerException)
        : base(message, innerException) => Error = Error.Unexpected(ModelsErrorCodes.ProviderUnavailable, message);

    /// <summary>A failure that an error describes.</summary>
    public ModelResolutionException(Error error)
        : base(error?.Message) => Error = error ?? throw new ArgumentNullException(nameof(error));

    /// <summary>Why the model cannot be resolved.</summary>
    public Error Error { get; }
}

/// <summary>The stable codes of the Models module's errors (design document 07, section 2).</summary>
public static class ModelsErrorCodes
{
    /// <summary>No installed plugin provides models under this id.</summary>
    public const string ProviderUnknown = "model.provider_unknown";

    /// <summary>There is no provider instance with this id, or of this name, in the workspace.</summary>
    public const string InstanceNotFound = "model.instance_not_found";

    /// <summary>The workspace already has an instance of this provider with this name.</summary>
    public const string InstanceNameTaken = "model.instance_name_taken";

    /// <summary>The settings do not meet the provider's schema, or another field is wrong.</summary>
    public const string Invalid = "model.invalid";

    /// <summary>The instance offers no model of this name.</summary>
    public const string ModelNotFound = "model.not_found";

    /// <summary>A manual model of this name already exists on the instance.</summary>
    public const string ModelExists = "model.exists";

    /// <summary>The model is disabled in the workspace (FR-MOD-008).</summary>
    public const string ModelDisabled = "model.disabled";

    /// <summary>The model cannot do what it is chosen for.</summary>
    public const string CapabilityMissing = "model.capability_missing";

    /// <summary>No model is named, and the workspace has no default for the capability.</summary>
    public const string NotConfigured = "model.not_configured";

    /// <summary>The text is not a model reference, or the capability is not one that has a default.</summary>
    public const string ReferenceInvalid = "model.reference_invalid";

    /// <summary>The provider could not be reached or asked for its models, or is failing for now.</summary>
    public const string ProviderUnavailable = "model.unavailable";

    /// <summary>The provider, or its instance's budget, is limiting calls; try again after the delay given.</summary>
    public const string RateLimited = "model.rate_limited";

    /// <summary>The provider did not answer in time.</summary>
    public const string Timeout = "model.timeout";

    /// <summary>The provider refused the instance's credentials.</summary>
    public const string AuthFailed = "model.auth_failed";

    /// <summary>The provider refused the request as it was made.</summary>
    public const string BadRequest = "model.bad_request";

    /// <summary>There is no model group with this id, or of this name, in the workspace (FR-MOD-013).</summary>
    public const string GroupNotFound = "model.group_not_found";

    /// <summary>The workspace already has a model group with this name.</summary>
    public const string GroupNameTaken = "model.group_name_taken";
}
