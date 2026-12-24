using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.ViewModels;

public sealed class TaskWorkspaceViewModel
{
    public IReadOnlyList<Subtask> Subtasks { get; init; } = [];
    public IReadOnlyList<TaskCommentViewModel> Comments { get; init; } = [];
    public IReadOnlyList<TaskActivityViewModel> Activity { get; init; } = [];
    public IReadOnlyList<TaskAttachmentViewModel> Attachments { get; init; } = [];
    public IReadOnlyList<TaskFollowerViewModel> Followers { get; init; } = [];
    public bool IsFollowing { get; init; }
}

public sealed record TaskCommentViewModel(Guid Id, string Body, string AuthorId, string AuthorName,
    DateTime CreatedAtUtc, DateTime? EditedAtUtc, Guid Version, IReadOnlyList<string> MentionIds, bool CanManage);

public sealed record TaskActivityViewModel(string ActorName, string Action, string Field,
    string? PreviousValue, string? NewValue, DateTime CreatedAtUtc);

public sealed record TaskAttachmentViewModel(Guid Id, string Name, int Length, bool CanPreview, bool CanRemove);
public sealed record TaskFollowerViewModel(string UserId, string Name, Guid? PhotoKey);

public sealed record InboxNotificationViewModel(Guid Id, Guid TargetId, string Code, string Title,
    string ActorName, string Message, DateTime CreatedAtUtc, bool IsRead, string Source);

public sealed record ProjectCardViewModel(int Completed, int Total, IReadOnlyList<ProjectUserViewModel> Members);
