using System;

namespace StandSure.Eventually;

/// <summary>CloudEvents structured JSON.</summary>
public static partial class ChangeEvents
{
    /// <summary>The event as CloudEvents structured JSON (<see cref="ChangeEvent.MediaType"/>).</summary>
    public static Result<ReadOnlyMemory<byte>> ToJson(ChangeEvent e) =>
        Result.Failure<ReadOnlyMemory<byte>>(Error.Unexpected("eventually.not_implemented", "ToJson is not implemented yet."));

    /// <summary>
    /// Reads CloudEvents structured JSON. Never throws: problems come back as one Validation error <c>event.invalid</c>
    /// with a child per problem. A null-valued optional attribute reads as unset.
    /// </summary>
    public static Result<ChangeEvent> FromJson(ReadOnlyMemory<byte> json) =>
        Result.Failure<ChangeEvent>(Error.Unexpected("eventually.not_implemented", "FromJson is not implemented yet."));
}
