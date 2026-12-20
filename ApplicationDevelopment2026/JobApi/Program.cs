using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Collections.Concurrent;
using System.Text.Json;

var app = WebApplication.CreateBuilder(args).Build();
await using var connection = await Broker.Connect();
await using var channel = await connection.CreateChannelAsync();

// К словарю обращаются и HTTP-запросы, и обработчик результатов.
var jobs = new ConcurrentDictionary<Guid, JobState>();

app.MapPost("/jobs", async (Input input) =>
{
    if (string.IsNullOrWhiteSpace(input.Text))
        return Results.BadRequest("Введите текст");

    var job = new JobTask { Id = Guid.NewGuid(), Text = input.Text };
    jobs[job.Id] = new JobState { Id = job.Id, Status = "ACCEPTED" };

    try
    {
        await Broker.Send(connection, "tasks", job);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error.Message);
        jobs.TryRemove(job.Id, out _);
        return Results.Problem("Очередь недоступна", statusCode: 503);
    }

    return Results.Accepted($"/jobs/{job.Id}", new { id = job.Id, status = "ACCEPTED" });
});

app.MapGet("/jobs/{id:guid}", (Guid id) =>
{
    if (jobs.TryGetValue(id, out var job))
        return Results.Ok(job);

    return Results.NotFound();
});

// Результаты читает один обработчик по очереди.
var consumer = new AsyncEventingBasicConsumer(channel);
consumer.ReceivedAsync += async (_, delivery) =>
{
    try
    {
        var result = JsonSerializer.Deserialize<JobCompleted>(delivery.Body.Span, JsonSerializerOptions.Web);
        if (result == null || result.Result == null)
            throw new JsonException("Пустой результат");

        if (jobs.TryGetValue(result.Id, out var job) && job.Status == "ACCEPTED")
        {
            jobs[result.Id] = new JobState
            {
                Id = result.Id,
                Status = "DONE",
                Result = result.Result,
                CompletedAt = result.CompletedAt
            };
        }
        else
        {
            Console.WriteLine($"Повторный или неизвестный результат {result.Id}");
        }
    }
    catch (JsonException error)
    {
        Console.Error.WriteLine(error.Message);
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
        return;
    }

    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
};

await channel.BasicConsumeAsync("results", autoAck: false, consumer: consumer);
await app.RunAsync();

class Input
{
    public string? Text { get; set; }
}

class JobState
{
    public required Guid Id { get; set; }
    public required string Status { get; set; }
    public Analysis? Result { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
