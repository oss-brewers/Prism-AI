using System.ClientModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Models.OpenAI.Common;

/// <summary>
/// Turns what the OpenAI SDK and HTTP throw into the platform's port failures: a refused credential or a rejected
/// request is permanent, a rate limit is throttled with the provider's delay, a server error, a dropped connection or a
/// timeout is transient, and an answer that cannot be read is permanent. A cancellation the caller asked for stays one.
/// </summary>
public static class OpenAIErrorMapper
{
    /// <summary>The failure an exception becomes, or null when it should stay as it is.</summary>
    public static Exception? Map(Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            PortException => null,
            OperationCanceledException when cancellationToken.IsCancellationRequested => null,
            ClientResultException result => FromStatus(result.Status, result),
            HttpRequestException { InnerException: PortException inner } => inner,
            HttpRequestException http when http.StatusCode is { } status => FromStatus((int)status, http),
            HttpRequestException or IOException => new TransientPortException("The provider could not be reached.", exception),
            OperationCanceledException or TimeoutException => new TimeoutPortException("The provider did not answer in time.", exception),
            JsonException or FormatException or InvalidOperationException or ArgumentOutOfRangeException or KeyNotFoundException =>
                new PermanentPortException("The provider's answer could not be read.", exception),
            _ => null,
        };
    }

    /// <summary>The failure an HTTP status of the provider is.</summary>
    public static PortException FromStatus(int status, Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return status switch
        {
            401 or 403 => new AuthenticationPortException("The provider refused the credentials.", cause),
            429 => new ThrottledPortException("The provider is limiting requests.", RetryAfter(cause) ?? TimeSpan.FromSeconds(1), cause),
            408 => new TimeoutPortException("The provider timed out the request (408).", cause),
            0 or >= 500 => new TransientPortException($"The provider failed ({(status == 0 ? "no answer" : status.ToString(CultureInfo.InvariantCulture))}).", cause),
            _ => new PermanentPortException($"The provider refused the request ({status.ToString(CultureInfo.InvariantCulture)}).", cause),
        };
    }

    /// <summary>The delay a provider asked for, in <c>retry-after-ms</c> or <c>Retry-After</c> (seconds or a date).</summary>
    public static TimeSpan? RetryAfter(Exception cause, TimeProvider? timeProvider = null)
    {
        if (cause is not ClientResultException { } result || result.GetRawResponse() is not { } response)
        {
            return null;
        }

        if (response.Headers.TryGetValue("retry-after-ms", out var milliseconds) && double.TryParse(milliseconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms >= 0)
        {
            return TimeSpan.FromMilliseconds(ms);
        }

        if (response.Headers.TryGetValue("Retry-After", out var value) && value is not null)
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
            {
                return TimeSpan.FromSeconds(seconds);
            }

            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                var wait = at - (timeProvider ?? TimeProvider.System).GetUtcNow();
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
        }

        return null;
    }
}

/// <summary>Applies <see cref="OpenAIErrorMapper"/> to a chat client, to its streams too.</summary>
public sealed class ErrorMappingChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var enumerator = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        yield break;
                    }
                }
                catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
                {
                    throw mapped;
                }

                yield return enumerator.Current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
    }
}
