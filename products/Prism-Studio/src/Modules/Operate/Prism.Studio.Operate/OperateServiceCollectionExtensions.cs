using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Operate.Inbox;

namespace Prism.Studio.Operate;

/// <summary>Registers the Operate module.</summary>
public static class OperateServiceCollectionExtensions
{
    /// <summary>Adds the inbox and its routes.</summary>
    public static IServiceCollection AddPrismStudioOperate(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<InboxService>();
        services.AddEndpointModule<InboxEndpoints>();
        return services;
    }
}
