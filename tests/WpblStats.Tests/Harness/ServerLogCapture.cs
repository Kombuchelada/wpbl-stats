using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace WpblStats.Tests.Harness;

/// <summary>
/// Keeps what a host logs, so a failed request can be reported with the throw behind it. A
/// page that faults is caught by the exception handler and reaches the test as a bare 500,
/// with the exception surviving only in the host's log — which the test host discards.
/// Without this a CI-only 500 is diagnosable solely by reproducing it (issue #56).
/// </summary>
/// <param name="minimum">
/// The level to keep from. Errors by default, which is what the site harness wants;
/// capture's tests ask for warnings, because a line an operator is meant to act on is
/// behaviour and not decoration — the paging guards in <c>ScheduleWatcher</c> report
/// nothing else.
/// </param>
public sealed class ServerLogCapture(LogLevel minimum = LogLevel.Error) : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    private LogLevel Minimum { get; } = minimum;

    /// <summary>Every line the host has logged at or above <paramref name="minimum"/> since
    /// it started, oldest first.</summary>
    public IReadOnlyList<string> Lines => [.. _lines];

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Record(string category, string message, Exception? exception) =>
        _lines.Enqueue(exception is null
            ? $"[{category}] {message}"
            : $"[{category}] {message}{Environment.NewLine}{exception}");

    private sealed class CapturingLogger(ServerLogCapture capture, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= capture.Minimum;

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
