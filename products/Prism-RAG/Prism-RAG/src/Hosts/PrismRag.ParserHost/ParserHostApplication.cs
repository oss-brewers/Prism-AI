using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.ParserHost;

/// <summary>The exit codes of the parser host.</summary>
internal static class ParserHostExitCodes
{
    /// <summary>It was told to stop, or its input ended.</summary>
    public const int Stopped = 0;

    /// <summary>A failure the process cannot carry on after, such as running out of memory.</summary>
    public const int Fatal = 70;

    /// <summary>The worker broke the protocol.</summary>
    public const int ProtocolError = 76;

    /// <summary>The plugins could not be loaded as configured.</summary>
    public const int Configuration = 78;
}

/// <summary>
/// The parser host as a program: it reads its settings from its environment, as the worker gives them, loads the plugins it
/// is told to, announces itself and serves operations until it is told to stop or its input ends.
/// </summary>
internal static class ParserHostApplication
{
    public static async Task<int> RunAsync(string[] args, Stream input, Stream output, CancellationToken cancellationToken)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environments.Production,
        });
        builder.Configuration.AddEnvironmentVariables().AddCommandLine(args);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
        builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

        using var host = Configure(builder, out var failure);
        if (host is null)
        {
            await Console.Error.WriteLineAsync(failure, cancellationToken).ConfigureAwait(false);
            return ParserHostExitCodes.Configuration;
        }

        var services = host.Services;
        var loop = new HostLoop(
            input,
            output,
            new ParseRequestHandler(services.GetServices<IDocumentParser>(), services.GetRequiredService<RequestBlobStore>(), services.GetRequiredService<ParserHostOptions>()),
            new AnalyzePageRequestHandler(services.GetServices<ILayoutAnalyzer>(), services.GetRequiredService<ParserHostOptions>()),
            services.GetRequiredService<ILogger<HostLoop>>(),
            new ThumbnailRequestHandler(services.GetServices<IThumbnailRenderer>()),
            new RenderPagesRequestHandler(services.GetServices<IPageRenderer>(), services.GetRequiredService<ParserHostOptions>()));
        return await loop.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Registers what the plugins need and loads them; returns null, and why, when they cannot be loaded.</summary>
    internal static IHost? Configure(HostApplicationBuilder builder, out string? failure)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(builder.Configuration.GetSection(ParserHostOptions.Section).Get<ParserHostOptions>() ?? new ParserHostOptions());

        // A parser stores its images in the operation's folder, for the worker to upload; the host reaches no store.
        builder.Services.AddSingleton<RequestBlobStore>();
        builder.Services.AddSingleton<IBlobStore>(provider => provider.GetRequiredService<RequestBlobStore>());
        try
        {
            var registry = PluginHost.Load(builder.Services, builder.Configuration, builder.Environment, PluginCatalog.FromHost(typeof(ParserHostApplication).Assembly), PluginLoadOptions.FromConfiguration(builder.Configuration));
            builder.Services.AddSingleton(registry);
        }
        catch (PluginLoadException exception)
        {
            failure = $"The parser host could not load its plugins: {exception.Message}";
            return null;
        }

        failure = null;
        return builder.Build();
    }
}
