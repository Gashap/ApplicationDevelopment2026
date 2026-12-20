using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text.Json;

await using var connection = await Broker.Connect();
await using var channel = await connection.CreateChannelAsync();
var completed = new Dictionary<Guid, JobCompleted>();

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

        // Если отправка не удалась, при повторной доставке берём готовый ответ.
        if (!completed.ContainsKey(job.Id))
        {
            await Task.Delay(2500);
            completed[job.Id] = new JobCompleted
            {
                Id = job.Id,
                Result = Analyze(job.Text),
                CompletedAt = DateTimeOffset.UtcNow
            };
        }

        await Broker.Send(connection, "results", completed[job.Id]);
        Console.WriteLine($"Результат {job.Id} отправлен, ACK через {delay} мс");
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

    // Подтверждаем задачу только после отправки результата.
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
