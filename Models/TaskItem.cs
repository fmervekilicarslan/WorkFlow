using WorkFlow.Mvc.Enums;

namespace WorkFlow.Mvc.Models;

public class TaskItem
{
    public Guid Id { get; private set; }
    public long CodeNumber { get; private set; }
    public string Code => $"{TaskCodePrefix}-{CodeNumber.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)}";
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }
    public string TaskCodePrefix { get; set; } = "WF";
    public Guid Version { get; private set; }
    public string? AssigneeId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public ApplicationUser? Assignee { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public ApplicationUser? Creator { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public ProjectPermissions Permissions => Project?.Permissions ?? new();

    public void AssignProjectCode(long number, string prefix)
    {
        CodeNumber = number;
        TaskCodePrefix = prefix;
    }
    internal void AdvanceVersion() => Version = Guid.NewGuid();
    public string Description { get; set; }
    public string Title { get; set; }
    public Status Status { get; set; }
    public TaskKind Kind { get; set; } = TaskKind.Task;
    public Priority Priority { get; set; }
    public DateTime CreatedDate { get; private set; }
    public DateTime? DueDate { get; set; }
    public string? OwnerId { get; private set; }

    public void AssignOwner(string ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId)) throw new ArgumentException("Geçerli bir kullanıcı gereklidir.", nameof(ownerId));
        if (OwnerId is not null && OwnerId != ownerId) throw new InvalidOperationException("Görev sahipliği değiştirilemez.");
        OwnerId = ownerId;
    }

    private TaskItem()
    {
        Title = string.Empty;
        Description = string.Empty;
    }

    public TaskItem(string title, string description, Priority priority, Status status)
    {
        Id = Guid.NewGuid();
        Title = title;
        Description = description;
        Priority = priority;
        Status = status;
        CreatedDate = DateTime.UtcNow;
    }

    internal TaskItem(Guid id, string title, string description, Priority priority, Status status)
        : this(title, description, priority, status) => Id = id;
}
