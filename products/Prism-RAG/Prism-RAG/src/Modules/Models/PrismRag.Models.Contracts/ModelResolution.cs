using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Contracts;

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
public interface IPlatformModelResolver : PrismRag.Abstractions.Models.IModelResolver, IDocumentModels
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

    /// <summary>
    /// The same resolver, bound to the workspace that owns the resource the work is for (FR-AGT-007). A resource is
    /// shared only inside its own workspace (design document 02, section 7), so the binding never crosses workspaces:
    /// it resolves in the owner's workspace when no other workspace's scope is open, as in a job or a system scope, and
    /// it refuses, with an <see cref="InvalidOperationException"/>, to resolve while another workspace's scope is open.
    /// </summary>
    IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace);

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

/// <summary>
/// A provider instance changed in a way that changes the clients made from it, or was deleted. The Models module frees
/// the clients it holds for the instance; a feature that keeps something derived from an instance may react as well.
/// </summary>
/// <param name="InstanceId">The instance.</param>
/// <param name="WorkspaceId">Its workspace.</param>
/// <param name="ProviderId">Its provider.</param>
/// <param name="Name">Its name after the change.</param>
/// <param name="CredentialVersion">Its credential version after the change; it rises with every change a client is made from.</param>
/// <param name="Deleted">True when the instance was deleted.</param>
public sealed record ProviderInstanceChanged(Guid InstanceId, WorkspaceId WorkspaceId, string ProviderId, string Name, int CredentialVersion, bool Deleted) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "models.provider_instance_changed";
}

/// <summary>
/// The errors a feature answers with when a model call fails (WP-2.8): each port failure of a provider becomes an error
/// with a <c>model.</c> code and the HTTP status of its kind.
/// </summary>
public static class ModelErrors
{
    /// <summary>The error a provider's failure is.</summary>
    public static Error From(PortException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            ThrottledPortException throttled => Error.RateLimited(
                ModelsErrorCodes.RateLimited,
                throttled.RetryAfter is { } wait ? $"The model provider is limiting calls. Try again in {Math.Ceiling(wait.TotalSeconds):0} seconds." : "The model provider is limiting calls. Try again shortly."),
            TimeoutPortException => Error.DependencyFailed(ModelsErrorCodes.Timeout, "The model provider did not answer in time."),
            TransientPortException => Error.DependencyFailed(ModelsErrorCodes.ProviderUnavailable, "The model provider is not answering. Try again shortly."),
            AuthenticationPortException => Error.DependencyFailed(ModelsErrorCodes.AuthFailed, "The model provider refused the instance's credentials. An administrator checks the instance's key."),
            _ => Error.Unprocessable(ModelsErrorCodes.BadRequest, "The model provider refused the request."),
        };
    }
}
