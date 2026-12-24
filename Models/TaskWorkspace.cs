namespace WorkFlow.Mvc.Models;

public sealed class TaskComment
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TaskId { get; init; }
    public string AuthorId { get; init; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? EditedAtUtc { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
    public string[] MentionIds { get; set; } = [];
}

public sealed class TaskActivity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TaskId { get; init; }
    public string ActorId { get; init; } = "";
    public DateTime CreatedAtUtc { get; init; }
    public string Action { get; init; } = "";
    public string Field { get; init; } = "";
    public string? PreviousValue { get; init; }
    public string? NewValue { get; init; }
}

public sealed class TaskFollower
{
    public Guid TaskId { get; init; }
    public string UserId { get; init; } = "";
}

public sealed class TaskAttachment
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TaskId { get; init; }
    public string UploaderId { get; init; } = "";
    public string Name { get; init; } = "";
    public string ContentType { get; init; } = "";
    public byte[] Data { get; init; } = [];
    public int Length { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public enum TaskNotificationKind { Assignment, Mention, Update, Comment }

public sealed class TaskNotification
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TaskId { get; init; }
    public string UserId { get; init; } = "";
    public string ActorId { get; init; } = "";
    public TaskNotificationKind Kind { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? ReadAtUtc { get; set; }
}
