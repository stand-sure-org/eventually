using System.Threading.Tasks;

using StandSure.Eventually.Contract;

namespace StandSure.Eventually.Tests;

// T019: the transport contract against the in-memory transport.
public sealed class InMemoryContractTests : TransportContract
{
    protected override ValueTask<IEventTransport> CreateTransportAsync() => ValueTask.FromResult<IEventTransport>(new InMemoryTransport());
}
