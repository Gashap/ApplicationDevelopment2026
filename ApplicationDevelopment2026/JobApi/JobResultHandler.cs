using Npgsql;
using System.Text.Json;

public static class JobResultHandler
{
    public static bool Apply(JobState job, JobCompleted result)
    {
        if (job.Id != result.Id || job.Status != "ACCEPTED") return false;
        job.Status = "DONE";
        job.Result = result.Result;
        job.CompletedAt = result.CompletedAt;
        return true;
    }

    public static async Task<JobState?> Find(NpgsqlConnection sql, Guid id)
    {
        await using var cmd = new NpgsqlCommand("SELECT status,result,completed_at FROM jobs WHERE id=$1", sql);
        cmd.Parameters.AddWithValue(id);
        await using var row = await cmd.ExecuteReaderAsync();
        if (!await row.ReadAsync()) return null;
        return new JobState
        {
            Id = id,
            Status = row.GetString(0),
            Result = row.IsDBNull(1) ? null : JsonSerializer.Deserialize<Analysis>(row.GetString(1), JsonSerializerOptions.Web),
            CompletedAt = row.IsDBNull(2) ? null : row.GetFieldValue<DateTimeOffset>(2)
        };
    }

    public static async Task<bool> Save(NpgsqlConnection sql, JobCompleted result)
    {
        var job = await Find(sql, result.Id);
        if (job == null || !Apply(job, result)) return false;

        // Повторная проверка в SQL защищает от параллельной доставки.
        await using var cmd = new NpgsqlCommand("""
            UPDATE jobs SET status='DONE', result=$2::jsonb, completed_at=$3
            WHERE id=$1 AND status='ACCEPTED'
            """, sql);
        cmd.Parameters.AddWithValue(job.Id);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(job.Result, JsonSerializerOptions.Web));
        cmd.Parameters.AddWithValue(result.CompletedAt);
        return await cmd.ExecuteNonQueryAsync() == 1;
    }
}

public class JobState
{
    public required Guid Id { get; set; }
    public required string Status { get; set; }
    public Analysis? Result { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
