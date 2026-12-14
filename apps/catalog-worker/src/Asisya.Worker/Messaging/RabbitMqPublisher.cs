using Asisya.Application.Products.BulkGeneration;
using Asisya.Worker.Configuration;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Asisya.Worker.Messaging;

internal sealed class RabbitMqConnectionFactory(IOptions<RabbitMqOptions> options)
{
    public Task<IConnection> CreateConnectionAsync(string clientName, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var factory = new ConnectionFactory
        {
            HostName = settings.Host,
            Port = settings.Port,
            UserName = settings.Username,
            Password = settings.Password,
            VirtualHost = settings.VirtualHost,
            RequestedHeartbeat = TimeSpan.FromSeconds(settings.HeartbeatSeconds),
            AutomaticRecoveryEnabled = false,
            TopologyRecoveryEnabled = false,
            ClientProvidedName = clientName,
        };
        return factory.CreateConnectionAsync(cancellationToken);
    }
}

internal sealed partial class RabbitMqPublisher(
    RabbitMqConnectionFactory connectionFactory,
    IOptions<RabbitMqOptions> rabbitOptions,
    IOptions<BulkGenerationRetryOptions> retryOptions,
    ILogger<RabbitMqPublisher> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public bool IsConnected => _channel is { IsOpen: true };

    public TimeSpan PublishTimeout => TimeSpan.FromSeconds(rabbitOptions.Value.PublishTimeoutSeconds);

    public async Task PublishAsync(
        string exchange, string routingKey, BasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PublishTimeout);
        try
        {
            await _gate.WaitAsync(timeout.Token);
            try
            {
                var channel = await EnsureChannelAsync(timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                properties.Persistent = true;
                await channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body, timeout.Token);
            }
            catch (PublishException)
            {
                throw;
            }
            catch
            {
                await ResetAsync();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The broker publication did not complete in time.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _gate.Dispose();
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        await ResetAsync();
        _connection = await connectionFactory.CreateConnectionAsync("asisya-worker-publisher", cancellationToken);
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await RabbitMqTopology.DeclareAsync(_channel, retryOptions.Value.RetryDelaysSeconds, cancellationToken);
        LogConnected();
        return _channel;
    }

    private async Task ResetAsync()
    {
        var channel = _channel;
        var connection = _connection;
        _channel = null;
        _connection = null;
        foreach (var resource in new IAsyncDisposable?[] { channel, connection })
        {
            try
            {
                if (resource is not null)
                {
                    await resource.DisposeAsync();
                }
            }
            catch (Exception ex) when (ex is OperationInterruptedException or AlreadyClosedException or IOException or ObjectDisposedException)
            {
                // Already broken
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "RabbitMQ publisher connected and topology declared")]
    private partial void LogConnected();
}
