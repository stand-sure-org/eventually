using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually;

/// <summary>
/// A transport in process memory, for tests. Delivery is synchronous: SendAsync returns after every matching subscriber
/// has run. A subscriber that throws is dropped for that message, as on a real backend. Filters follow NATS:
/// <c>*</c> matches one token and <c>&gt;</c>, last, matches the rest. Subscriptions with the same name and filter take
/// turns, in the order they subscribed.
/// </summary>
public sealed class InMemoryTransport : IEventTransport
{
    private readonly Lock gate = new();
    private readonly List<TransportMessage> sent = [];
    private readonly List<Subscription> subscriptions = [];
    private readonly Dictionary<(string Name, string Filter), int> turns = new();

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
        List<Subscription> targets;
        lock (this.gate)
        {
            this.sent.Add(message);
            targets = this.Targets(tokens);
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
    public Task<Result<IAsyncDisposable>> SubscribeAsync(
        string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Topics.ValidateFilter(filter)
            .Bind(valid => name is null ? Result.Success(valid) : Topics.ValidateSubscriptionName(name).Map(_ => valid))
            .Map(valid => this.Subscribe(valid, name, onMessage)));
    }

    private IAsyncDisposable Subscribe(string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage)
    {
        var subscription = new Subscription(this, filter, name, onMessage);
        lock (this.gate)
        {
            this.subscriptions.Add(subscription);
        }

        return subscription;
    }

    // Callers hold the gate. Every private subscription that matches, and one member of each matching group, in turn.
    private List<Subscription> Targets(string[] tokens)
    {
        List<Subscription> targets = [];
        HashSet<(string, string)> groupsSeen = [];

        foreach (var subscription in this.subscriptions)
        {
            if (!Matches(subscription.Tokens, tokens))
            {
                continue;
            }

            if (subscription.Group is not { } group)
            {
                targets.Add(subscription);
                continue;
            }

            if (!groupsSeen.Add(group))
            {
                continue;
            }

            // Every member has the same filter, so every member matches.
            var members = this.subscriptions.Where(s => s.Group == group).ToList();
            var turn = this.turns.GetValueOrDefault(group) % members.Count;
            this.turns[group] = (turn + 1) % members.Count;
            targets.Add(members[turn]);
        }

        return targets;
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

    private sealed class Subscription(
        InMemoryTransport owner, string filter, string? name, Func<TransportMessage, CancellationToken, Task> onMessage)
        : IAsyncDisposable
    {
        public string[] Tokens { get; } = filter.Split('.');

        public (string Name, string Filter)? Group { get; } = name is null ? null : (name, filter);

        public Func<TransportMessage, CancellationToken, Task> OnMessage => onMessage;

        public ValueTask DisposeAsync()
        {
            lock (owner.gate)
            {
                if (owner.subscriptions.Remove(this)
                    && this.Group is { } group
                    && !owner.subscriptions.Exists(s => s.Group == group))
                {
                    owner.turns.Remove(group);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
