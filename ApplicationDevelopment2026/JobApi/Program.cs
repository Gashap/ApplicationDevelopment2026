using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text.Json;

var app = WebApplication.CreateBuilder(args).Build();
await using var db = await Store.Open("api");
await using var init = db.CreateCommand("""
    CREATE TABLE IF NOT EXISTS jobs (
        id uuid PRIMARY KEY, status text NOT NULL, result jsonb, completed_at timestamptz
    )
    """);
await init.ExecuteNonQueryAsync();
await using var connection = await Broker.Connect();
await using var channel = await connection.CreateChannelAsync();
_ = Relay.Run(db, connection, "tasks");

app.MapPost("/jobs", async (Input input) =>
{
    if (string.IsNullOrWhiteSpace(input.Text))
        return Results.BadRequest("Введите текст");

    var job = new JobTask { Id = Guid.NewGuid(), Text = input.Text };
    await using var sql = await db.OpenConnectionAsync();
    await using var tx = await sql.BeginTransactionAsync();
    await using var insert = new NpgsqlCommand("INSERT INTO jobs(id,status) VALUES ($1,'ACCEPTED')", sql);
    insert.Parameters.AddWithValue(job.Id);
    await insert.ExecuteNonQueryAsync();
    await Store.Enqueue(sql, "JobTask", job);
    await tx.CommitAsync();
    return Results.Accepted($"/jobs/{job.Id}", new { id = job.Id, status = "ACCEPTED" });
});

app.MapGet("/jobs/{id:guid}", async (Guid id) =>
{
    await using var sql = await db.OpenConnectionAsync();
    var job = await JobResultHandler.Find(sql, id);
    if (job == null) return Results.NotFound();
    return Results.Ok(job);
});

var consumer = new AsyncEventingBasicConsumer(channel);
consumer.ReceivedAsync += async (_, delivery) =>
{
    try
    {
        var result = JsonSerializer.Deserialize<JobCompleted>(delivery.Body.Span, JsonSerializerOptions.Web);
        if (result == null || result.Result == null) throw new JsonException("Пустой результат");
        if (!Guid.TryParse(delivery.BasicProperties.MessageId, out var messageId)) messageId = result.Id;

        await using var sql = await db.OpenConnectionAsync();
        await using var tx = await sql.BeginTransactionAsync();
        bool changed = false;
        if (await Store.FirstDelivery(sql, "api", messageId))
            changed = await JobResultHandler.Save(sql, result);
        await tx.CommitAsync();
        Console.WriteLine(changed ? $"Applied {messageId}" : $"Ignored {messageId}");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error.Message);
        if (error is not JsonException) await Task.Delay(1000);
        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: error is not JsonException);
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
