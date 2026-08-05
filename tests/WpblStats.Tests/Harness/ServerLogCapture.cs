using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace WpblStats.Tests.Harness;

/// <summary>
/// Keeps the errors the site logs, so a failed request can be reported with the throw
/// behind it. A page that faults is caught by the exception handler and reaches the test
/// as a bare 500, with the exception surviving only in the host's log — which the test
/// host discards. Without this a CI-only 500 is diagnosable solely by reproducing it
/// (issue #56).
/// </summary>
public sealed class ServerLogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _errors = new();

    /// <summary>Every error the site has logged since it started, oldest first.</summary>
    public IReadOnlyList<string> Errors => [.. _errors];

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Record(string category, string message, Exception? exception) =>
        _errors.Enqueue(exception is null
            ? $"[{category}] {message}"
            : $"[{category}] {message}{Environment.NewLine}{exception}");

    private sealed class CapturingLogger(ServerLogCapture capture, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                capture.Record(category, formatter(state, exception), exception);
        }
    }
}
