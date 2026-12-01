using System;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually.Tests;

/// <summary>A transport whose sends do whatever the test says: fail, throw or wait.</summary>
internal sealed class ScriptedTransport(Func<TransportMessage, CancellationToken, Task<Result<Unit>>> send) : IEventTransport
{
    public int Sends { get; private set; }

    public Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct)
    {
        this.Sends++;
        return send(message, ct);
    }

    public Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct) =>
        Task.FromResult(Result.Failure<IAsyncDisposable>(Error.Unexpected("test.not_supported", "The scripted transport doesn't subscribe.")));

    public static ScriptedTransport Failing(Error error) => new((_, _) => Task.FromResult(Result.Failure<Unit>(error)));

    public static ScriptedTransport Throwing(Exception exception) => new((_, _) => throw exception);
}
