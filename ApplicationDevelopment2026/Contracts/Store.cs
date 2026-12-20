using Npgsql;
using System.Text.Json;

public static class Store
{
    public static async Task<NpgsqlDataSource> Open(string schema)
    {
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? "Host=postgres;Database=jobs;Username=jobs;Password=jobs-demo");
        settings.SearchPath = schema;
        var db = NpgsqlDataSource.Create(settings.ConnectionString);
        // У каждого сервиса своя схема. Имена задаются только в Program.cs.
        await using var init = db.CreateCommand($"""
            CREATE SCHEMA IF NOT EXISTS {schema};
            CREATE TABLE IF NOT EXISTS outbox (
                id uuid PRIMARY KEY, event_type text NOT NULL, payload jsonb NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(), published_at timestamptz
            );
            CREATE INDEX IF NOT EXISTS pending ON outbox(created_at) WHERE published_at IS NULL;
            CREATE TABLE IF NOT EXISTS processed (
                consumer text NOT NULL, message_id uuid NOT NULL, processed_at timestamptz DEFAULT now(),
                PRIMARY KEY (consumer, message_id)
            );
            """);
        await init.ExecuteNonQueryAsync();
        return db;
    }

    // Все команды на этом соединении входят в транзакцию вызывающего метода.
    public static async Task<bool> FirstDelivery(NpgsqlConnection db, string consumer, Guid messageId)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO processed(consumer,message_id) VALUES ($1,$2) ON CONFLICT DO NOTHING", db);
        cmd.Parameters.AddWithValue(consumer);
        cmd.Parameters.AddWithValue(messageId);
        return await cmd.ExecuteNonQueryAsync() == 1;
    }

    public static async Task Enqueue(NpgsqlConnection db, string type, object message)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO outbox(id,event_type,payload) VALUES ($1,$2,$3::jsonb)", db);
        cmd.Parameters.AddWithValue(Guid.NewGuid());
        cmd.Parameters.AddWithValue(type);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(message, JsonSerializerOptions.Web));
        await cmd.ExecuteNonQueryAsync();
    }
}
