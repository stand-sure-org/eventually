using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

using PublicApiGenerator;

using Xunit;

namespace StandSure.Eventually.ApprovalTests;

/// <summary>
/// Fails when a package's public API differs from its <c>PublicApi*.verified.txt</c>, so a breaking change can't slip in unnoticed.
/// An intended change is approved by replacing the verified file with the received one.
/// </summary>
public sealed class PublicApiTests
{
    [Fact]
    public void PublicApi_HasNotChanged() => Verify(typeof(ChangeEvent).Assembly, "PublicApi");

    [Fact]
    public void NatsPublicApi_HasNotChanged() => Verify(typeof(Nats.NatsTransport).Assembly, "PublicApi.Nats");

    [Fact]
    public void RabbitMqPublicApi_HasNotChanged() => Verify(typeof(RabbitMq.RabbitMqTransport).Assembly, "PublicApi.RabbitMq");

    private static void Verify(Assembly assembly, string name)
    {
        var actual = Normalize(assembly.GeneratePublicApi());
        var verifiedPath = Path.Combine(SourceDirectory(), name + ".verified.txt");
        var receivedPath = Path.Combine(SourceDirectory(), name + ".received.txt");
        var expected = File.Exists(verifiedPath) ? Normalize(File.ReadAllText(verifiedPath)) : null;

        if (expected == actual)
        {
            File.Delete(receivedPath);
            return;
        }

        File.WriteAllText(receivedPath, actual);

        // The received API is in the message too, so a CI run that can't hand back the file still shows it.
        Assert.Fail(
            $"The public API differs from the approved snapshot. Review '{receivedPath}' against '{verifiedPath}'; "
            + "if the change is intended, replace the verified file with the received file. Received:\n"
            + actual);
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() + "\n";

    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
