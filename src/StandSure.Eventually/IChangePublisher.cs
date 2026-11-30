using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>Publishes one event per persisted mutation.</summary>
public interface IChangePublisher
{
    /// <summary>
    /// Builds, validates and sends the event. Validation is returned as is. A transport failure is returned too, after
    /// one log entry at Error and the optional <see cref="EventuallyOptions.OnUndelivered"/> handler.
    /// Throws only <see cref="System.OperationCanceledException"/>.
    /// </summary>
    Task<Result<Unit>> PublishAsync(EntityChange change, CancellationToken ct);
}
