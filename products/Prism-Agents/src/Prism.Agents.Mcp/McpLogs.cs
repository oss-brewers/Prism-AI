using Microsoft.Extensions.Logging;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Mcp;

/// <summary>The log of the MCP SDK, as Prism-Agents passes it on (SEC-4, SEC-13): its trace level, which writes whole protocol messages (a
/// tool's arguments and results, which are content and may carry a credential a server echoes), is dropped; every other line, and the text of
/// its exception, is masked of every secret value revealed in the process (Prism Gateway's <see cref="SecretMasker"/>).</summary>
internal sealed class McpLogs(ILoggerFactory inner) : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => new Masking(inner.CreateLogger(categoryName));

    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

    // The host's factory is the host's to dispose.
    public void Dispose()
    {
    }

    private sealed class Masking(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel > LogLevel.Trace && inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var text = SecretMasker.Mask(formatter(state, exception));
            if (exception is not null)
            {
                text += Environment.NewLine + SecretMasker.Mask($"{exception.GetType().FullName}: {exception.Message}");
            }

            inner.Log(logLevel, eventId, text, null, static (message, _) => message);
        }
    }
}
