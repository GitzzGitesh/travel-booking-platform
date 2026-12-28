using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TravelBooking.ProviderContracts;

/// <summary>
/// F-81: captures every log entry of every category (System.Net.Http.* included), with its formatted message and its
/// structured values, so a test can assert that no personal or card data reaches a log. Test-only, no package.
/// </summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<(string Category, string Text)> Entries { get; } = new();

    /// <summary>Synthetic personal and card data the tests send and echo back; none of it may appear in a log.</summary>
    public static IReadOnlyList<string> SyntheticPii { get; } =
    [
        "Testina", "Examplesson", "testina.examplesson@example.test", "+44 20 7946 0958", "1990-04-01", "XX1234567", "1 Test Street", "TE5 7ST", "4242424242424242",
    ];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);

    /// <summary>Every captured text that carries one of <see cref="SyntheticPii"/>; empty when the logs are clean.</summary>
    public IReadOnlyList<string> Leaks() =>
        [.. Entries.Where(e => SyntheticPii.Any(value => e.Text.Contains(value, StringComparison.OrdinalIgnoreCase))).Select(e => $"{e.Category}: {e.Text}")];

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<(string, string)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            entries.Enqueue((category, $"scope: {state}"));
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(" ", pairs.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            entries.Enqueue((category, $"{formatter(state, exception)} | {values} | {exception}"));
        }
    }
}
