namespace WorkFlow.Mvc.Models;

public sealed class Subtask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public bool Completed { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}
