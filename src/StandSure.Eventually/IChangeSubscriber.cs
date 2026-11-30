using System;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>Receives change events. Malformed messages and handler failures are counted and dropped, never redelivered.</summary>
public interface IChangeSubscriber
{
    /// <summary>Calls <paramref name="handler"/> for each event whose topic matches <paramref name="filter"/>, until disposed.</summary>
    Result<IAsyncDisposable> Subscribe(string filter, Func<ChangeEvent, CancellationToken, Task> handler);
}
