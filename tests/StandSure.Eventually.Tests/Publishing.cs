using System;
using System.Threading;
using System.Threading.Tasks;

namespace StandSure.Eventually.Tests;

internal static class Publishing
{
    internal const string InvoiceTopic = "standsure.eventually.StandSure%2EBilling%2EInvoice.update.42.t1";

    internal static readonly Error Down = Error.Unavailable("test.backend.down", "The backend is down.");

    internal static EventuallyOptions Options(Func<UndeliveredEvent, CancellationToken, Task>? onUndelivered = null) =>
        new() { Source = Fixtures.Source, OnUndelivered = onUndelivered };

    internal static ChangePublisher Publisher(
        IEventTransport transport,
        RecordingLogger<ChangePublisher>? logger = null,
        EventuallyOptions? options = null) =>
        new(transport, options ?? Options(), new FixedTime(Fixtures.Now), logger ?? new RecordingLogger<ChangePublisher>());
}
