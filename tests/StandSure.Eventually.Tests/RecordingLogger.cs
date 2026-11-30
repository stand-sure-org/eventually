using System;
using System.Collections.Generic;

using Microsoft.Extensions.Logging;

namespace StandSure.Eventually.Tests;

/// <summary>A logger that keeps every entry, and optionally notes each one in a shared journal to check ordering.</summary>
internal sealed class RecordingLogger<T>(List<string>? journal = null) : ILogger<T>
{
    public List<LogEntry> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var fields = new Dictionary<string, object?>();
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (var pair in pairs)
            {
                fields[pair.Key] = pair.Value;
            }
        }

        this.Entries.Add(new LogEntry(logLevel, formatter(state, exception), fields, exception));
        journal?.Add($"log:{logLevel}");
    }
}
