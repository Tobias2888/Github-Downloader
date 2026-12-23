using LoggerLib;
using MicrosoftLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace GithubDownloader.Daemon.Hosting;

/// <summary>Writes warnings and errors of ASP.NET Core to the daemon's log file.</summary>
public sealed class LoggerForwardingProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new ForwardingLogger(categoryName);

    public void Dispose() { }

    private sealed class ForwardingLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(MicrosoftLogLevel logLevel) => logLevel is >= MicrosoftLogLevel.Warning and < MicrosoftLogLevel.None;

        public void Log<TState>(MicrosoftLogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string message = $"{category}: {formatter(state, exception)}{(exception is null ? "" : $"\n{exception}")}";
            _ = logLevel == MicrosoftLogLevel.Warning ? Logger.LogW(message) : Logger.LogE(message);
        }
    }
}
