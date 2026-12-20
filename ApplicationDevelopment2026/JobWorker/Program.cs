using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text.Json;

await using var connection = await Broker.Connect();
await using var channel = await connection.CreateChannelAsync();
await using var db = await Store.Open("worker");
await using var init = db.CreateCommand("CREATE TABLE IF NOT EXISTS analyses(job_id uuid PRIMARY KEY, result jsonb NOT NULL, completed_at timestamptz NOT NULL)");
await init.ExecuteNonQueryAsync();
_ = Relay.Run(db, connection, "results");

// Для эксперимента с остановкой до ACK. Обычно задержка равна нулю.
int.TryParse(Environment.GetEnvironmentVariable("ACK_DELAY_MS"), out int delay);

// Берём следующую задачу только после подтверждения предыдущей.
await channel.BasicQosAsync(0, 1, false);
var consumer = new AsyncEventingBasicConsumer(channel);
consumer.ReceivedAsync += async (_, delivery) =>
{
    try
    {
        var job = JsonSerializer.Deserialize<JobTask>(delivery.Body.Span, JsonSerializerOptions.Web);
        if (job == null || string.IsNullOrWhiteSpace(job.Text))
            throw new JsonException("Задача без текста");

        Console.WriteLine($"Задача {job.Id}, redelivered={delivery.Redelivered}");


        if (!Guid.TryParse(delivery.BasicProperties.MessageId, out var messageId)) messageId = job.Id;
        await using var sql = await db.OpenConnectionAsync();
        await using var tx = await sql.BeginTransactionAsync();
        if (await Store.FirstDelivery(sql, "worker", messageId))
        {
            await Task.Delay(2500);
            var completed = new JobCompleted
            {
                Id = job.Id,
                Result = Analyze(job.Text),
                CompletedAt = DateTimeOffset.UtcNow
            };
            await using var insert = new NpgsqlCommand("""
                INSERT INTO analyses(job_id,result,completed_at) VALUES ($1,$2::jsonb,$3)
                ON CONFLICT DO NOTHING
                """, sql);
            insert.Parameters.AddWithValue(job.Id);
            insert.Parameters.AddWithValue(JsonSerializer.Serialize(completed.Result, JsonSerializerOptions.Web));
            insert.Parameters.AddWithValue(completed.CompletedAt);
            if (await insert.ExecuteNonQueryAsync() == 1)
                await Store.Enqueue(sql, "JobCompleted", completed);
        }
        await tx.CommitAsync();
        Console.WriteLine($"Задача {job.Id} сохранена, ACK через {delay} мс");
        if (delay > 0)
            await Task.Delay(delay);
    }
    catch (JsonException error)
    {
        // Повторная доставка не исправит неверный формат.
        Console.Error.WriteLine(error.Message);
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
        return;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error.Message);
        await Task.Delay(1000);
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: true);
        return;
    }

    // Подтверждаем задачу только после фиксации результата и outbox.
    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
};

await channel.BasicConsumeAsync("tasks", autoAck: false, consumer: consumer);
Console.WriteLine("Слушаю очередь tasks");
await Task.Delay(Timeout.Infinite);

static Analysis Analyze(string text)
{
    // Пустой список разделителей означает любые пробельные символы.
    string[] words = text.Split(Array.Empty<char>(), StringSplitOptions.RemoveEmptyEntries);
    return new Analysis
    {
        WordCount = words.Length,
        CharacterCount = text.Length
    };
}
