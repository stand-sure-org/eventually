using System;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>Settings for publishing.</summary>
public sealed class EventuallyOptions
{
    /// <summary>This service's CloudEvents source, one URI reference per producing service. Required.</summary>
    public Uri? Source { get; set; }

    /// <summary>The cap on audit data, in UTF-8 bytes.</summary>
    public int MaxDataBytes { get; set; } = EventContext.DefaultMaxDataBytes;

    /// <summary>
    /// Runs after the Error log entry when the transport doesn't take an event: a local file, a dead-letter table, a
    /// metric. Its own failure is logged, never thrown. The library keeps no buffer and never retries.
    /// </summary>
    public Func<UndeliveredEvent, CancellationToken, Task>? OnUndelivered { get; set; }
}
