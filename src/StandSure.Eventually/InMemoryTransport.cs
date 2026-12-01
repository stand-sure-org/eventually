using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>
/// A transport in process memory, for tests. Delivery is synchronous: SendAsync returns after every matching subscriber
/// has run. A subscriber that throws is dropped for that message, as on a real backend. Filters follow NATS:
/// <c>*</c> matches one token and <c>&gt;</c>, last, matches the rest.
/// </summary>
public sealed class InMemoryTransport : IEventTransport
{
    private readonly Lock gate = new();
    private readonly List<TransportMessage> sent = [];
    private readonly List<Subscription> subscriptions = [];

    /// <summary>Every message sent, in order.</summary>
    public IReadOnlyList<TransportMessage> Sent
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.sent];
            }
        }
    }

    /// <inheritdoc />
    public async Task<Result<Unit>> SendAsync(TransportMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        var tokens = message.Topic.Split('.');
        Subscription[] targets;
        lock (this.gate)
        {
            this.sent.Add(message);
            targets = [.. this.subscriptions.Where(s => Matches(s.Filter, tokens))];
        }

        foreach (var subscription in targets)
        {
            try
            {
                await subscription.OnMessage(message, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // At most once: a subscriber's failure is its own and never fails the send.
            }
        }

        return Result.Success();
    }

    /// <inheritdoc />
    public Task<Result<IAsyncDisposable>> SubscribeAsync(string filter, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(this.Subscribe(filter, onMessage));
    }

    private Result<IAsyncDisposable> Subscribe(string filter, Func<TransportMessage, CancellationToken, Task> onMessage)
    {

        var tokens = (filter ?? string.Empty).Split('.');
        if (!IsValidFilter(tokens))
        {
            return Result.Failure<IAsyncDisposable>(Error.Validation("filter.invalid", $"'{filter}' is not a valid filter."));
        }

        var subscription = new Subscription(this, tokens, onMessage);
        lock (this.gate)
        {
            this.subscriptions.Add(subscription);
        }

        return Result.Success<IAsyncDisposable>(subscription);
    }

    private static bool IsValidFilter(string[] tokens)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Length == 0 || token.Any(char.IsWhiteSpace))
            {
                return false;
            }

            if (token.Contains('>', StringComparison.Ordinal) && (token != ">" || i != tokens.Length - 1))
            {
                return false;
            }

            if (token.Contains('*', StringComparison.Ordinal) && token != "*")
            {
                return false;
            }
        }

        return true;
    }

    private static bool Matches(string[] filter, string[] topic)
    {
        for (var i = 0; i < filter.Length; i++)
        {
            if (filter[i] == ">")
            {
                return topic.Length > i;
            }

            if (i >= topic.Length || (filter[i] != "*" && !string.Equals(filter[i], topic[i], StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return filter.Length == topic.Length;
    }

    private sealed class Subscription(InMemoryTransport owner, string[] filter, Func<TransportMessage, CancellationToken, Task> onMessage)
        : IAsyncDisposable
    {
        public string[] Filter => filter;

        public Func<TransportMessage, CancellationToken, Task> OnMessage => onMessage;

        public ValueTask DisposeAsync()
        {
            lock (owner.gate)
            {
                owner.subscriptions.Remove(this);
            }

            return ValueTask.CompletedTask;
        }
    }
}
