using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Files;
using Prism.Agents.Security;

namespace Prism.Agents.Storage.InMemory;

/// <summary>One set of in-memory stores for each service provider, so that the six stores share one state without the state being a service
/// a host could replace by mistake.</summary>
internal sealed class InMemoryStoreHolder
{
    private readonly ConditionalWeakTable<IServiceProvider, InMemoryStores> _stores = [];

    public InMemoryStores Get(IServiceProvider services) =>
        _stores.GetValue(services, static s =>
        {
            var options = s.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
            var time = s.GetRequiredService<TimeProvider>();
            return new InMemoryStores(time, options.Stores.InMemory, new ContentProtector(s.GetService<IRedactor>(), keys: null, options.Redaction.AllowLossyResume, time),
                new FileLimits(options.Files));
        });
}
