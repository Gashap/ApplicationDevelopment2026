// Задача из очереди tasks
public class JobTask
{
    public required Guid Id { get; set; }
    public required string Text { get; set; }
}

public class Analysis
{
    public required int WordCount { get; set; }
    public required int CharacterCount { get; set; }
}

// Событие из очереди results
public class JobCompleted
{
    public required Guid Id { get; set; }
    public required Analysis Result { get; set; }
    public required DateTimeOffset CompletedAt { get; set; }
}
