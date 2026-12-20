using Npgsql;
using RabbitMQ.Client;

public static class Relay
{
    public static async Task Run(NpgsqlDataSource db, IConnection broker, string queue)
    {
        while (true)
        {
            try
            {
                if (!await PublishNext(db, broker, queue))
                    await Task.Delay(150);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                await Task.Delay(1000);
            }
        }
    }

    static async Task<bool> PublishNext(NpgsqlDataSource db, IConnection broker, string queue)
    {
        await using var connection = await db.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using var select = new NpgsqlCommand("""
            SELECT id,event_type,payload::text FROM outbox WHERE published_at IS NULL
            ORDER BY created_at,id LIMIT 1 FOR UPDATE SKIP LOCKED
            """, connection);

        Guid id;
        string type, payload;
        await using (var row = await select.ExecuteReaderAsync())
        {
            if (!await row.ReadAsync()) return false;
            id = row.GetGuid(0);
            type = row.GetString(1);
            payload = row.GetString(2);
        }

        await Broker.Send(broker, queue, id, type, payload);
        Console.WriteLine($"Published {type} {id}");

        // Только для интеграционного теста. Файл переживает рестарт контейнера.
        const string marker = "/tmp/outbox-crashed";
        if (Environment.GetEnvironmentVariable("CRASH_AFTER_PUBLISH") == "1" && !File.Exists(marker))
        {
            File.WriteAllText(marker, id.ToString());
            Console.WriteLine($"Crash before mark {id}");
            Environment.Exit(42);
        }

        await using var mark = new NpgsqlCommand("UPDATE outbox SET published_at=now() WHERE id=$1", connection);
        mark.Parameters.AddWithValue(id);
        await mark.ExecuteNonQueryAsync();
        await tx.CommitAsync();
        return true;
    }
}
