using System;
using System.Collections.Generic;

using Microsoft.Extensions.Logging;

namespace StandSure.Eventually.Tests;

/// <summary>One recorded log call: its level, rendered message, structured fields and exception.</summary>
internal sealed record LogEntry(LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Fields, Exception? Exception);
