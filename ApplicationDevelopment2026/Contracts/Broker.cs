using RabbitMQ.Client;
using System.Text;

public static class Broker
{
    public static async Task<IConnection> Connect()
    {
        var factory = new ConnectionFactory
        {
            HostName = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "rabbitmq",
            UserName = "jobs",
            Password = "jobs-demo"
        };

        var connection = await factory.CreateConnectionAsync();
        // Любой сервис может запуститься первым.
        await using var channel = await connection.CreateChannelAsync();
        await channel.QueueDeclareAsync("tasks", durable: true, exclusive: false, autoDelete: false);
        await channel.QueueDeclareAsync("results", durable: true, exclusive: false, autoDelete: false);
        return connection;
    }

    public static async Task Send(IConnection connection, string queue, Guid id, string type, string payload)
    {
        // Отдельный канал для каждой отправки, чтобы запросы не мешали друг другу.
        var options = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);
        await using var channel = await connection.CreateChannelAsync(options);

        var body = Encoding.UTF8.GetBytes(payload);
        var properties = new BasicProperties { MessageId = id.ToString(), Type = type, Persistent = true, ContentType = "application/json" };

        // Ждём подтверждения от RabbitMQ, что сообщение принято.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await channel.BasicPublishAsync("", queue, true, properties, body, timeout.Token);
    }
}
