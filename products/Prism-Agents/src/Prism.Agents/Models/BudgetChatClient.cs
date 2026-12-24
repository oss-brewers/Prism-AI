using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Storage;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>Decorator 4 of the model chain, the last of Prism-Agents' (design 05, section 2; AGT-3, ORC-4): refuses a call that the run's
/// budget cannot cover, before any provider is reached. It estimates the request with the token counter of each model the step could be
/// answered from (<see cref="IModelCatalogue.GetTokenCounter"/>), reserves the estimated prompt and the maximum output, and the estimated cost
/// where the run has a cost budget; then asks Prism Gateway for the step's client, calls it, and settles the reservation with the
/// <see cref="ModelCallUsage"/> that comes back. A failed call releases its reservation. The gateway's client is not kept: it is asked for when
/// a request has passed the budget, once for each call. What that client, or a decorator of the gateway, throws that is not the gateway's is
/// wrapped as <see cref="ModelCallFaultException"/>: a failed model call that ends the run, never a failure of the host that repeats it. A part of
/// the run's input that history keeps in the file store is loaded first, so that the estimate, the gateway's check of the route's capabilities and
/// the provider see the bytes the caller gave (design 04, section 9.2; <see cref="Runtime.InputPartFiles"/>).</summary>
internal sealed class BudgetChatClient(RunModelContext context, StepModelClientFactory models, IFileStore? files = null, ILogger? logger = null) : IChatClient
{
    /// <summary>The file store that parts of the input are loaded from.</summary>
    public IFileStore? Files => files;

    /// <summary>Where a part that is gone is reported.</summary>
    public ILogger? Logger => logger;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = await Runtime.InputPartFiles.LoadAsync(files, context.Tenant, messages as IList<ChatMessage> ?? [.. messages], logger, cancellationToken);
        var reservation = await ReserveAsync(list, options, cancellationToken);
        try
        {
            // No tool a provider runs reaches the gateway unless the step may offer it (WP-6.10), whatever a hook beneath the journal added.
            options = Tools.ProviderRunToolPolicy.Strip(options, context.HostedTools);
            ChatResponse response;
            try
            {
                using var client = await models.GetChatClientAsync(context, list, options, cancellationToken);
                response = await client.GetResponseAsync(list, options, cancellationToken);
            }
            catch (Exception e) when (ModelCallFaultException.Wraps(e, cancellationToken))
            {
                throw new ModelCallFaultException(e);
            }

            reservation.Settle(StepUsageReader.Read(response).Usage);
            return response;
        }
        finally
        {
            reservation.Release();
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = await Runtime.InputPartFiles.LoadAsync(files, context.Tenant, messages as IList<ChatMessage> ?? [.. messages], logger, cancellationToken);
        var reservation = await ReserveAsync(list, options, cancellationToken);
        try
        {
            options = Tools.ProviderRunToolPolicy.Strip(options, context.HostedTools);
            using var client = await Guard(models.GetChatClientAsync(context, list, options, cancellationToken), cancellationToken);
            ModelCallUsage? usage = null;
            UsageDetails? reported = null;
            await using var updates = Open(client, list, options, cancellationToken);
            while (await Guard(updates.MoveNextAsync(), cancellationToken))
            {
                var update = updates.Current;

                // Forwarded before anything else is done with it (design 05, section 2: streaming).
                yield return update;
                usage ??= update.GetGatewayUsage();
                foreach (var content in update.Contents)
                {
                    if (content is UsageContent u)
                    {
                        (reported ??= new UsageDetails()).Add(u.Details);
                    }
                }
            }

            reservation.Settle(usage is not null ? StepUsageReader.From(usage).Usage
                : StepUsageReader.Read(new ChatResponse { Usage = reported }).Usage);
        }
        finally
        {
            reservation.Release();
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
        // Owns nothing: the gateway's client of each call is disposed with the call.
    }

    // What the gateway's client, or a decorator of the gateway above it, throws that is not the gateway's is a failed model call
    // (ModelCallFaultException), not a failure of the host. A streamed call is guarded at each update, since an iterator cannot catch around a yield.
    private static IAsyncEnumerator<ChatResponseUpdate> Open(IChatClient client, IList<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        try
        {
            return client.GetStreamingResponseAsync(messages, options, ct).GetAsyncEnumerator(ct);
        }
        catch (Exception e) when (ModelCallFaultException.Wraps(e, ct))
        {
            throw new ModelCallFaultException(e);
        }
    }

    private static async ValueTask<T> Guard<T>(ValueTask<T> call, CancellationToken ct)
    {
        try
        {
            return await call;
        }
        catch (Exception e) when (ModelCallFaultException.Wraps(e, ct))
        {
            throw new ModelCallFaultException(e);
        }
    }

    /// <summary>The estimate of a request on each model that could answer it, the largest of them: the prompt by the model's token counter,
    /// the output at the request's maximum or else the model's.</summary>
    internal async ValueTask<(long Tokens, decimal? Cost)> EstimateAsync(IList<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var route = await models.ResolveAsync(context, ct);
        var catalogue = models.Catalogue;
        long tokens = 0;
        decimal? cost = route.Count == 0 ? null : 0m;
        foreach (var model in route)
        {
            var prompt = (long)catalogue!.GetTokenCounter(model).Count(messages, options);
            var output = (long)(options?.MaxOutputTokens ?? model.MaxOutputTokens ?? 0);
            tokens = Math.Max(tokens, prompt + output);
            var estimate = catalogue.EstimateCost(model, prompt, output);
            cost = cost is null || estimate is null ? null : Math.Max(cost.Value, estimate.Value);
        }

        return (tokens, cost);
    }

    private async ValueTask<ModelBudgetReservation> ReserveAsync(IList<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var (tokens, cost) = await EstimateAsync(messages, options, ct);
        return context.Budget.Reserve(tokens, cost);
    }
}
