using System.Net;
using System.Net.Sockets;
using Asisya.Worker.Messaging;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(Asisya.IntegrationTests.Infrastructure.RabbitMqFixture))]

namespace Asisya.IntegrationTests.Infrastructure;

public sealed class RabbitMqFixture : IAsyncLifetime
{
    public const string Image = "rabbitmq:4.4.1-management-alpine";
    public const string Username = "asisya-test";
    public const string Password = "asisya-test-password";

    private readonly RabbitMqContainer _broker = CreateBroker();

    public string Host => _broker.Hostname;

    public int Port => _broker.GetMappedPublicPort(5672);

    public async ValueTask InitializeAsync() => await _broker.StartAsync();

    public async ValueTask DisposeAsync() => await _broker.DisposeAsync();

    public Task<IConnection> ConnectAsync() => ConnectAsync(Host, Port);

    public static Task<IConnection> ConnectAsync(string host, int port) =>
        new ConnectionFactory { HostName = host, Port = port, UserName = Username, Password = Password }.CreateConnectionAsync();

    public static (RabbitMqContainer Broker, int Port) CreateRestartableBroker()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return (CreateBroker(builder => builder.WithPortBinding(port, 5672)), port);
    }

    public async Task<IDictionary<string, object?>> WaitForDeadLetterAsync(string messageId, CancellationToken cancellationToken)
    {
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        IDictionary<string, object?>? headers = null;
        await Eventually.SucceedsAsync(async () =>
        {
            while (await channel.BasicGetAsync(RabbitMqTopology.DeadLetterQueue, autoAck: true, cancellationToken) is { } message)
            {
                if (message.BasicProperties.MessageId == messageId)
                {
                    headers = message.BasicProperties.Headers ?? new Dictionary<string, object?>();
                    return true;
                }
            }

            return false;
        }, cancellationToken);
        return headers!;
    }

    private static RabbitMqContainer CreateBroker(Func<RabbitMqBuilder, RabbitMqBuilder>? configure = null)
    {
        var builder = new RabbitMqBuilder(Image).WithUsername(Username).WithPassword(Password);
        return (configure?.Invoke(builder) ?? builder).Build();
    }
}

public static class Eventually
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    public static async Task SucceedsAsync(Func<Task<bool>> condition, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? DefaultTimeout);
        while (!await condition())
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Condition not met within {(timeout ?? DefaultTimeout).TotalSeconds} s.");
            }
        }
    }
}
