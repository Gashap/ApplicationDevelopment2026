using Xunit;

public class JobResultHandlerTests
{
    [Fact]
    public void SameEventTwice_ChangesStateOnlyOnce()
    {
        var id = Guid.NewGuid();
        var job = new JobState { Id = id, Status = "ACCEPTED" };
        var message = new JobCompleted
        {
            Id = id,
            Result = new Analysis { WordCount = 4, CharacterCount = 25 },
            CompletedAt = DateTimeOffset.UtcNow
        };

        Assert.True(JobResultHandler.Apply(job, message));
        var first = job;
        Assert.Equal("DONE", first.Status);
        Assert.Equal(4, first.Result.WordCount);
        Assert.Equal(25, first.Result.CharacterCount);
        Assert.Equal(message.CompletedAt, first.CompletedAt);

        Assert.False(JobResultHandler.Apply(job, message));
        Assert.Same(message.Result, job.Result);
        Assert.Equal("DONE", job.Status);
        Assert.Equal(message.CompletedAt, job.CompletedAt);
    }
}
