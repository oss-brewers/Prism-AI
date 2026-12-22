using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace PrismRag.Plugins.Queue.AzureServiceBus;

/// <summary>
/// The client the job queue and the event bus share, the senders of their two topics, and the management of the
/// topics and subscriptions, which are made when they are first needed: the jobs' topic, whose listeners each have a
/// subscription filtered to their queue that the service removes once its listener has gone, and the events' topic.
/// </summary>
internal sealed class ServiceBusBroker : IAsyncDisposable
{
    private static readonly TimeSpan _shortestIdle = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _longestLock = TimeSpan.FromMinutes(5);

    private readonly ServiceBusQueueOptions _options;
    private readonly ServiceBusClient _client;
    private readonly ServiceBusAdministrationClient _administration;
    private readonly ConcurrentDictionary<string, Lazy<Task>> _topics = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new(StringComparer.Ordinal);

    public ServiceBusBroker(ServiceBusQueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        var connection = options.ConnectionStringFile is { Length: > 0 } file ? File.ReadAllText(file).Trim() : options.ConnectionString;
        if (!string.IsNullOrWhiteSpace(connection))
        {
            _client = new ServiceBusClient(connection);
            _administration = new ServiceBusAdministrationClient(options.AdministrationConnectionString ?? connection);
        }
        else if (options.FullyQualifiedNamespace is { Length: > 0 } space)
        {
            var identity = new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = options.ManagedIdentityClientId });
            _client = new ServiceBusClient(space, identity);
            _administration = new ServiceBusAdministrationClient(space, identity);
        }
        else
        {
            throw new InvalidOperationException("Set ConnectionString, ConnectionStringFile or FullyQualifiedNamespace for Azure Service Bus.");
        }
    }

    public ServiceBusQueueOptions Options => _options;

    public ServiceBusClient Client => _client;

    public string JobsTopic => _options.Prefix + "-jobs";

    public string EventsTopic => _options.Prefix + "-events";

    /// <summary>
    /// A name the service accepts for a subscription, at most 50 characters: the name itself when it is plain and short
    /// enough, and otherwise a readable part of it and a hash of the whole.
    /// </summary>
    public static string SubscriptionName(string name)
    {
        if (name.Length <= 50 && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            return name;
        }

        var readable = new string([.. name.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' ? character : '_').Take(25)]);
        return readable + "_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..24];
    }

    /// <summary>
    /// True for an exception that means Service Bus could not be reached or refused the call. The administration client
    /// ends its tries with an aggregate of such failures, which is one as well (D-R1-69).
    /// </summary>
    public static bool IsFailure(Exception exception) =>
        exception is ServiceBusException or RequestFailedException or AuthenticationFailedException or UnauthorizedAccessException or TimeoutException
        || (exception is AggregateException { InnerExceptions.Count: > 0 } aggregate && aggregate.InnerExceptions.All(IsFailure));

    /// <summary>Sends a message to a topic, making the topic first when it is new to this host.</summary>
    public async Task SendAsync(string topic, ServiceBusMessage message, CancellationToken cancellationToken)
    {
        await TopicAsync(topic, cancellationToken).ConfigureAwait(false);
        var sender = _senders.GetOrAdd(topic, _client.CreateSender);
        await sender.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes a listener's subscription to the jobs' topic, which receives only the signals of its queue.</summary>
    public async Task<string> ListenerAsync(string queue, CancellationToken cancellationToken)
    {
        await TopicAsync(JobsTopic, cancellationToken).ConfigureAwait(false);
        var name = "w-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var filter = new SqlRuleFilter("queue = @queue");
        filter.Parameters["@queue"] = queue;
        await _administration.CreateSubscriptionAsync(
            new CreateSubscriptionOptions(JobsTopic, name) { AutoDeleteOnIdle = _shortestIdle, DefaultMessageTimeToLive = TimeSpan.FromMinutes(1) },
            new CreateRuleOptions("queue", filter),
            cancellationToken).ConfigureAwait(false);
        return name;
    }

    /// <summary>Makes a subscription to the events' topic when there is none of the name, with the settings' deliveries and lock.</summary>
    public async Task SubscriptionAsync(string name, CancellationToken cancellationToken)
    {
        await TopicAsync(EventsTopic, cancellationToken).ConfigureAwait(false);
        if (await _administration.SubscriptionExistsAsync(EventsTopic, name, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            await _administration.CreateSubscriptionAsync(
                new CreateSubscriptionOptions(EventsTopic, name)
                {
                    MaxDeliveryCount = _options.EventMaximumDeliveries,
                    LockDuration = _options.EventVisibilityTimeout < _longestLock ? _options.EventVisibilityTimeout : _longestLock,
                    AutoDeleteOnIdle = _options.SubscriptionInactivity > _shortestIdle ? _options.SubscriptionInactivity : _shortestIdle,
                    DeadLetteringOnMessageExpiration = true,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists)
        {
            // Another host made it at the same time.
        }
    }

    /// <summary>Asks the namespace whether the events' topic is there, which proves the namespace and the credentials.</summary>
    public async Task<bool> ProbeAsync(CancellationToken cancellationToken) =>
        (await _administration.TopicExistsAsync(EventsTopic, cancellationToken).ConfigureAwait(false)).Value;

    /// <summary>Removes a listener's subscription when its listener stops; the service would remove it after five idle minutes anyway.</summary>
    public async Task RemoveListenerAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await _administration.DeleteSubscriptionAsync(JobsTopic, name, cancellationToken).ConfigureAwait(false);
        }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
            // Gone already.
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var sender in _senders.Values)
        {
            await sender.DisposeAsync().ConfigureAwait(false);
        }

        await _client.DisposeAsync().ConfigureAwait(false);
    }

    private Task TopicAsync(string topic, CancellationToken cancellationToken)
    {
        var made = _topics.GetOrAdd(topic, name => new Lazy<Task>(() => CreateTopicAsync(name)));
        if (made.Value.IsFaulted)
        {
            _topics.TryRemove(KeyValuePair.Create(topic, made));
        }

        return made.Value.WaitAsync(cancellationToken);
    }

    private async Task CreateTopicAsync(string topic)
    {
        if (await _administration.TopicExistsAsync(topic, CancellationToken.None).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            await _administration.CreateTopicAsync(topic, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists)
        {
            // Another host made it at the same time.
        }
    }
}
