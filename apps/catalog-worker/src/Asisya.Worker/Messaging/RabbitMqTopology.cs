using System.Globalization;
using RabbitMQ.Client;

namespace Asisya.Worker.Messaging;

internal static class RabbitMqTopology
{
    public const string CommandsExchange = "catalog.commands";
    public const string RetryExchange = "catalog.retry";
    public const string DeadLetterExchange = "catalog.dlx";
    public const string Queue = "catalog.bulk-generation";
    public const string DeadLetterQueue = "catalog.bulk-generation.dlq";
    public const string RoutingKey = "products.bulk.generate";

    public const int DeliveryLimit = 10;

    public static string RetryQueue(int delaySeconds) => string.Create(CultureInfo.InvariantCulture, $"{Queue}.retry.{delaySeconds}s");

    public static string RetryRoutingKey(int delaySeconds) => string.Create(CultureInfo.InvariantCulture, $"retry.{delaySeconds}s");

    public static async Task DeclareAsync(IChannel channel, IEnumerable<int> retryDelaysSeconds, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(CommandsExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync(RetryExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync(DeadLetterExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);

        await DeclareQueueAsync(channel, Queue, new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = DeadLetterExchange,
            ["x-dead-letter-routing-key"] = RoutingKey,
            ["x-delivery-limit"] = DeliveryLimit,
        }, cancellationToken);
        await channel.QueueBindAsync(Queue, CommandsExchange, RoutingKey, cancellationToken: cancellationToken);

        await DeclareQueueAsync(channel, DeadLetterQueue, [], cancellationToken);
        await channel.QueueBindAsync(DeadLetterQueue, DeadLetterExchange, RoutingKey, cancellationToken: cancellationToken);

        foreach (var delay in retryDelaysSeconds.Distinct())
        {
            await DeclareQueueAsync(channel, RetryQueue(delay), new Dictionary<string, object?>
            {
                ["x-message-ttl"] = delay * 1000,
                ["x-dead-letter-exchange"] = CommandsExchange,
                ["x-dead-letter-routing-key"] = RoutingKey,
            }, cancellationToken);
            await channel.QueueBindAsync(RetryQueue(delay), RetryExchange, RetryRoutingKey(delay), cancellationToken: cancellationToken);
        }
    }

    private static Task<QueueDeclareOk> DeclareQueueAsync(
        IChannel channel, string name, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        arguments["x-queue-type"] = "quorum";
        if (arguments.ContainsKey("x-dead-letter-exchange"))
        {
            arguments["x-dead-letter-strategy"] = "at-least-once";
            arguments["x-overflow"] = "reject-publish";
        }

        return channel.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false, arguments, cancellationToken: cancellationToken);
    }
}
