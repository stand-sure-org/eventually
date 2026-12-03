using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;

using RabbitMQ.Client;

namespace StandSure.Eventually.RabbitMq.Tests;

/// <summary>
/// A connection with no broker behind it, so the transport's queue declarations can be checked in GitHub CI. Its
/// channels record each queue declaration and binding, optionally pass calls on to a real channel, and answer
/// everything else with a completed task or a default value.
/// </summary>
internal sealed class FakeBroker
{
    private readonly List<Declaration> declared = [];
    private readonly List<Binding> bound = [];

    /// <summary>What the next consume throws, if anything.</summary>
    public Exception? ConsumeFails { get; init; }

    public IReadOnlyList<Declaration> Declared
    {
        get
        {
            lock (this.declared)
            {
                return [.. this.declared];
            }
        }
    }

    public IReadOnlyList<Binding> Bound
    {
        get
        {
            lock (this.bound)
            {
                return [.. this.bound];
            }
        }
    }

    public IConnection Connection() =>
        Proxy.Create<IConnection>((method, args) => method.Name == nameof(IConnection.CreateChannelAsync)
            ? Task.FromResult(this.Channel())
            : Proxy.Default(method));

    private IChannel Channel() =>
        Proxy.Create<IChannel>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(IChannel.QueueDeclareAsync):
                    var queue = (string)args[0]!;
                    lock (this.declared)
                    {
                        var arguments = (IDictionary<string, object?>?)args[4];
                        this.declared.Add(new Declaration(
                            queue, (bool)args[1]!, (bool)args[2]!, (bool)args[3]!, arguments?.TryGetValue("x-expires", out var expires) == true ? expires : null, arguments?.Count ?? 0));
                    }

                    return Task.FromResult(new QueueDeclareOk(queue.Length == 0 ? "amq.gen-fake" : queue, 0, 0));

                case nameof(IChannel.QueueBindAsync):
                    lock (this.bound)
                    {
                        this.bound.Add(new Binding((string)args[0]!, (string)args[1]!, (string)args[2]!));
                    }

                    return Task.CompletedTask;

                case nameof(IChannel.BasicConsumeAsync):
                    return this.ConsumeFails is { } fails ? Task.FromException<string>(fails) : Task.FromResult("fake-consumer");

                case "get_" + nameof(IChannel.IsOpen):
                    return true;

                default:
                    return Proxy.Default(method);
            }
        });

    internal sealed record Declaration(string Queue, bool Durable, bool Exclusive, bool AutoDelete, object? Expires, int ArgumentCount);

    internal sealed record Binding(string Queue, string Exchange, string Key);
}

/// <summary>An interface implemented by one function of the method called and its arguments.</summary>
/// <remarks>Public and unsealed, because DispatchProxy derives its generated type from it.</remarks>
public class Proxy : DispatchProxy
{
    private Func<MethodInfo, object?[], object?> answer = (method, _) => Default(method);

    public static T Create<T>(Func<MethodInfo, object?[], object?> answer)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Proxy>();
        ((Proxy)(object)proxy).answer = answer;
        return proxy;
    }

    /// <summary>A completed task, a default value, or nothing, whichever the method returns.</summary>
    public static object? Default(MethodInfo method)
    {
        var type = method.ReturnType;

        if (type == typeof(void))
        {
            return null;
        }

        if (type == typeof(Task))
        {
            return Task.CompletedTask;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var result = type.GenericTypeArguments[0];
            var value = result.IsValueType ? Activator.CreateInstance(result) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [value]);
        }

        // Covers ValueTask and ValueTask<T>, whose default is already completed.
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => this.answer(targetMethod!, args ?? []);
}
