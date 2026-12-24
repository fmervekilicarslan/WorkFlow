using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.ViewModels;

namespace WorkFlow.Mvc.Services;

internal sealed class TaskWorkspaceException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class TaskWorkspaceService(WorkFlowDbContext db, ICurrentUser currentUser)
{
    private readonly ProjectAuthorization authorization = new(db, currentUser);
    private readonly InvitationInbox invitationInbox = new(db, currentUser);

    public TaskWorkspaceViewModel Read(TaskItem task)
    {
        var visible = authorization.AccessibleTasks().Where(item => item.Id == task.Id);
        var comments = db.TaskComments.AsNoTracking().Where(item => visible.Any(candidate => candidate.Id == item.TaskId))
            .OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id).ToList();
        var activity = db.TaskActivities.AsNoTracking().Where(item => visible.Any(candidate => candidate.Id == item.TaskId))
            .OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id).ToList();
        var followers = db.TaskFollowers.AsNoTracking().Where(item => visible.Any(candidate => candidate.Id == item.TaskId) &&
            db.ProjectMembers.Any(member => member.ProjectId == task.ProjectId && member.UserId == item.UserId))
            .Select(item => item.UserId).ToList();
        var attachments = db.TaskAttachments.AsNoTracking().Where(item => visible.Any(candidate => candidate.Id == item.TaskId))
            .OrderBy(item => item.CreatedAtUtc)
            .Select(item => new { item.Id, item.Name, item.Length, item.ContentType, item.UploaderId }).ToList();
        var ids = comments.Select(item => item.AuthorId).Concat(activity.Select(item => item.ActorId)).Concat(followers).Distinct().ToArray();
        var users = db.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .Select(user => new TaskFollowerViewModel(user.Id, user.DisplayName ?? user.UserName ?? "Kullanıcı", user.PhotoKey))
            .ToDictionary(user => user.UserId);
        string Name(string id) => users.GetValueOrDefault(id)?.Name ?? "Kullanıcı";

        return new TaskWorkspaceViewModel
        {
            Subtasks = ReadSubtasks(db, visible),
            Comments = comments.Select(item => new TaskCommentViewModel(item.Id, item.Body, item.AuthorId, Name(item.AuthorId),
                item.CreatedAtUtc, item.EditedAtUtc, item.Version, item.MentionIds,
                task.Permissions.CanEditTask && item.AuthorId == currentUser.UserId)).ToList(),
            Activity = activity.Select(item => new TaskActivityViewModel(Name(item.ActorId), item.Action, item.Field,
                item.PreviousValue, item.NewValue, item.CreatedAtUtc)).ToList(),
            Followers = followers.Select(id => users.GetValueOrDefault(id)).OfType<TaskFollowerViewModel>()
                .OrderBy(item => item.Name).ToList(),
            IsFollowing = currentUser.UserId is { } actor && followers.Contains(actor),
            Attachments = attachments.Select(item => new TaskAttachmentViewModel(item.Id, item.Name, item.Length,
                IsImage(item.ContentType), CanRemove(task.Permissions, item.UploaderId))).ToList()
        };
    }

    public static IReadOnlyList<Subtask> ReadSubtasks(WorkFlowDbContext database, IQueryable<TaskItem> visibleTasks) =>
        database.Subtasks.AsNoTracking().Where(row => visibleTasks.Any(task => task.Id == row.TaskId))
            .OrderBy(row => row.Completed).ThenBy(row => row.Title).ThenBy(row => row.Id).ToList();

    public (Guid Version, string? Value) EditField(Guid id, Guid version, string field, string? value) =>
        Write(id, (task, project, actor) =>
        {
            AssertVersion(task.Version, version);
            var before = TaskAudit.Values.From(task);
            switch (field)
            {
                case "title":
                    task.Title = value?.Trim() ?? "";
                    value = task.Title;
                    break;
                case "description":
                    task.Description = value?.Trim() ?? "";
                    value = task.Description;
                    break;
                case "priority":
                    if (!Enum.TryParse<Priority>(value, out var priority) || !Enum.IsDefined(priority)) throw InvalidField();
                    task.Priority = priority;
                    value = ((int)priority).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "status":
                    if (!Enum.TryParse<Status>(value, out var status) || !Enum.IsDefined(status)) throw InvalidField();
                    task.Status = status;
                    value = ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "assignee":
                    if (!project.CanAssignTask) throw new TaskWorkspaceException(403, "Görev atama yetkiniz bulunmuyor.");
                    if (value?.Length > 450) throw InvalidField();
                    value = string.IsNullOrWhiteSpace(value) ? null : value;
                    authorization.ValidateAssignee(task.ProjectId, value);
                    task.AssigneeId = value;
                    break;
                case "dueDate":
                    task.DueDate = ParseDueDate(value);
                    value = task.DueDate.HasValue ? TaskDates.LocalDate(task.DueDate.Value).ToString("dd.MM.yyyy") : null;
                    break;
                default:
                    throw InvalidField();
            }
            TaskService.AlanlariDogrula(task.Title, task.Description, task.Priority, task.Status, task.DueDate);
            TaskAudit.Changed(db, task, actor, before);
            return (task.Version, value);
        });

    public void AddComment(Guid id, string? body, string[] mentionIds)
        => AddComment(Guid.NewGuid(), id, body, mentionIds);

    internal void AddComment(Guid commentId, Guid id, string? body, string[] mentionIds)
    {
        var text = CommentBody(body);
        Write(id, (task, _, actor) =>
        {
            var mentions = EligibleMentions(task.ProjectId, text, mentionIds);
            db.TaskComments.Add(new TaskComment
            {
                Id = commentId, TaskId = id, AuthorId = actor, Body = text, CreatedAtUtc = DateTime.UtcNow, MentionIds = mentions
            });
            TaskAudit.Add(db, id, actor, "Yorum eklendi", "Yorum", null, "Eklendi");
            TaskAudit.Notify(db, task, actor, includeFollowers: true, mentions: mentions, comment: true);
            return true;
        });
    }

    public void EditComment(Guid id, Guid commentId, Guid version, string? body, string[] mentionIds)
    {
        var text = CommentBody(body);
        Write(id, (task, _, actor) =>
        {
            var comment = OwnComment(id, commentId, actor, version);
            var mentions = EligibleMentions(task.ProjectId, text, mentionIds);
            if (comment.Body == text && comment.MentionIds.SequenceEqual(mentions)) return false;
            var added = mentions.Except(comment.MentionIds).ToArray();
            comment.Body = text;
            comment.MentionIds = mentions;
            comment.EditedAtUtc = DateTime.UtcNow;
            comment.Version = Guid.NewGuid();
            TaskAudit.Add(db, id, actor, "Yorum düzenlendi", "Yorum", "Önceki sürüm", "Düzenlendi");
            TaskAudit.Notify(db, task, actor, includeFollowers: false, mentions: added);
            return true;
        });
    }

    public void DeleteComment(Guid id, Guid commentId, Guid version) =>
        Write(id, (_, _, actor) =>
        {
            db.TaskComments.Remove(OwnComment(id, commentId, actor, version));
            TaskAudit.Add(db, id, actor, "Yorum silindi", "Yorum", "Yayımlandı", "Silindi");
            return true;
        });

    public void SetFollowing(Guid id, bool follow) =>
        Write(id, (task, _, actor) =>
        {
            var existing = db.TaskFollowers.Find(id, actor);
            if ((existing is not null) == follow) return false;
            if (follow)
            {
                authorization.ValidateAssignee(task.ProjectId, actor);
                db.TaskFollowers.Add(new TaskFollower { TaskId = id, UserId = actor });
            }
            else db.TaskFollowers.Remove(existing!);
            TaskAudit.Add(db, id, actor, follow ? "Görev takip edildi" : "Takip bırakıldı", "Takip", follow ? "Kapalı" : "Açık", follow ? "Açık" : "Kapalı");
            return true;
        });

    internal void Upload(Guid id, TaskAttachmentContent file, Guid? attachmentId = null) =>
        Write(id, (task, _, actor) =>
        {
            if (db.TaskAttachments.Count(item => item.TaskId == id) >= 10)
                throw new GecersizGorevException("Bir göreve en fazla 10 dosya eklenebilir.");
            db.TaskAttachments.Add(new TaskAttachment
            {
                Id = attachmentId ?? Guid.NewGuid(), TaskId = id, UploaderId = actor, Name = file.Name, ContentType = file.ContentType,
                Data = file.Bytes, Length = file.Bytes.Length, CreatedAtUtc = DateTime.UtcNow
            });
            TaskAudit.Add(db, id, actor, "Dosya eklendi", "Dosya eki", null, file.Name);
            TaskAudit.Notify(db, task, actor, includeFollowers: true);
            return true;
        });

    public TaskAttachment? Download(Guid attachmentId)
    {
        var visible = authorization.AccessibleTasks();
        return db.TaskAttachments.AsNoTracking()
            .SingleOrDefault(item => item.Id == attachmentId && visible.Any(task => task.Id == item.TaskId));
    }

    public void RemoveAttachment(Guid id, Guid attachmentId) =>
        Write(id, (task, project, actor) =>
        {
            var item = db.TaskAttachments.SingleOrDefault(item => item.Id == attachmentId && item.TaskId == id)
                ?? throw new TaskWorkspaceException(404, "Dosya bulunamadı.");
            if (!CanRemove(project, item.UploaderId)) throw new TaskWorkspaceException(403, "Bu dosyayı kaldırma yetkiniz bulunmuyor.");
            db.TaskAttachments.Remove(item);
            TaskAudit.Add(db, id, actor, "Dosya kaldırıldı", "Dosya eki", item.Name, null);
            TaskAudit.Notify(db, task, actor, includeFollowers: true);
            return true;
        });

    public IReadOnlyList<InboxNotificationViewModel> Notifications()
    {
        var notes = VisibleNotifications();
        var tasks = authorization.AccessibleTasks();
        var taskNotes = (from note in notes.AsNoTracking()
            join task in tasks.AsNoTracking() on note.TaskId equals task.Id
            join actor in db.Users.AsNoTracking() on note.ActorId equals actor.Id
            orderby note.CreatedAtUtc descending, note.Id
            select new { note.Id, note.TaskId, task.CodeNumber, task.TaskCodePrefix, task.Title,
                ActorName = actor.DisplayName ?? actor.UserName ?? "Kullanıcı", note.Kind, note.CreatedAtUtc, note.ReadAtUtc })
            .AsEnumerable().Select(row => new InboxNotificationViewModel(row.Id, row.TaskId,
                row.TaskCodePrefix + "-" + row.CodeNumber.ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
                row.Title, row.ActorName, NotificationText(row.Kind), row.CreatedAtUtc, row.ReadAtUtc.HasValue, "task")).ToList();
        return taskNotes.Concat(invitationInbox.Read()).OrderByDescending(item => item.CreatedAtUtc)
            .ThenBy(item => item.Id).ToList();
    }

    public int UnreadNotificationCount() => VisibleNotifications().Count(item => item.ReadAtUtc == null) + invitationInbox.Unread();

    public bool MarkRead(Guid id, string source = "task")
    {
        if (source != "task") return invitationInbox.MarkRead(id, source);
        var now = DateTime.UtcNow;
        return VisibleNotifications().Where(item => item.Id == id)
            .ExecuteUpdate(change => change.SetProperty(item => item.ReadAtUtc, item => item.ReadAtUtc ?? now)) != 0;
    }

    public IReadOnlyDictionary<Guid, ProjectCardViewModel> Cards(IReadOnlyList<Project> projects)
    {
        if (projects.Count == 0) return new Dictionary<Guid, ProjectCardViewModel>();
        var ids = projects.Select(project => project.Id).ToArray();
        var counts = authorization.AccessibleTasks().Where(task => ids.Contains(task.ProjectId)).GroupBy(task => task.ProjectId)
            .Select(group => new { Id = group.Key, Total = group.Count(), Completed = group.Count(task => task.Status == Status.Completed) })
            .ToDictionary(item => item.Id);
        var visible = authorization.AccessibleProjects();
        var members = db.ProjectMembers.AsNoTracking()
            .Where(member => ids.Contains(member.ProjectId) && visible.Any(project => project.Id == member.ProjectId))
            .OrderBy(member => member.Role).ThenBy(member => member.User.DisplayName ?? member.User.UserName)
            .Select(member => new { member.ProjectId, User = new ProjectUserViewModel(member.UserId,
                member.User.DisplayName ?? member.User.UserName ?? "Kullanıcı", "", member.User.PhotoKey, member.Role) })
            .ToList().ToLookup(item => item.ProjectId, item => item.User);
        return projects.ToDictionary(project => project.Id, project =>
        {
            var count = counts.GetValueOrDefault(project.Id);
            return new ProjectCardViewModel(count?.Completed ?? 0, count?.Total ?? 0, members[project.Id].ToList());
        });
    }

    internal static bool IsImage(string type) => type is "image/png" or "image/jpeg";

    private IQueryable<TaskNotification> VisibleNotifications()
    {
        var visible = authorization.AccessibleTasks();
        var actor = currentUser.UserId;
        return db.TaskNotifications.Where(item => item.UserId == actor && visible.Any(task => task.Id == item.TaskId));
    }

    private T Write<T>(Guid id, Func<TaskItem, ProjectPermissions, string, T> change)
    {
        var actor = currentUser.UserId ?? throw new TaskWorkspaceException(404, "Görev bulunamadı.");
        using var transaction = db.Database.BeginTransaction();
        var projectId = authorization.AccessibleTasks().Where(task => task.Id == id)
            .Select(task => (Guid?)task.ProjectId).SingleOrDefault();
        var project = projectId.HasValue ? authorization.Lock(projectId.Value) : null;
        if (project is null) throw new TaskWorkspaceException(404, "Görev bulunamadı.");
        if (!project.Permissions.CanEditTask) throw new TaskWorkspaceException(403, "Bu görev salt okunur.");
        var task = db.Tasks.SingleOrDefault(task => task.Id == id && task.ProjectId == project.Id)
            ?? throw new TaskWorkspaceException(404, "Görev bulunamadı.");
        db.Entry(task).Reload();
        if (db.Entry(task).State == EntityState.Detached)
            throw new TaskWorkspaceException(404, "Görev bulunamadı.");
        var result = change(task, project.Permissions, actor);
        db.SaveChanges();
        transaction.Commit();
        return result;
    }

    private TaskComment OwnComment(Guid id, Guid commentId, string actor, Guid version)
    {
        var comment = db.TaskComments.SingleOrDefault(item => item.Id == commentId && item.TaskId == id)
            ?? throw new TaskWorkspaceException(404, "Yorum bulunamadı.");
        db.Entry(comment).Reload();
        if (db.Entry(comment).State == EntityState.Detached) throw new TaskWorkspaceException(404, "Yorum bulunamadı.");
        if (comment.AuthorId != actor) throw new TaskWorkspaceException(403, "Yalnızca kendi yorumunuzu değiştirebilirsiniz.");
        AssertVersion(comment.Version, version);
        return comment;
    }

    private string[] EligibleMentions(Guid projectId, string text, string[] ids)
    {
        if (ids.Length > 20 || ids.Any(id => id.Length > 450))
            throw new GecersizGorevException("Bir yorumda en fazla 20 kişiden bahsedebilirsiniz.");
        if (ids.Length == 0) return [];
        return db.ProjectMembers.Where(member => member.ProjectId == projectId && ids.Contains(member.UserId))
            .Select(member => new { member.UserId, Name = member.User.DisplayName ?? member.User.UserName ?? "Kullanıcı" })
            .AsEnumerable().Where(member => text.Contains("@" + member.Name, StringComparison.OrdinalIgnoreCase))
            .Select(member => member.UserId).Order(StringComparer.Ordinal).ToArray();
    }

    private bool CanRemove(ProjectPermissions permissions, string uploader) =>
        permissions.CanEditTask && (uploader == currentUser.UserId || permissions.Role is ProjectRole.Owner or ProjectRole.Admin);

    private static void AssertVersion(Guid current, Guid supplied)
    {
        if (current != supplied) throw new TaskWorkspaceException(409, "Bu kayıt başka bir işlemle değişti. Sayfayı yenileyip yeniden deneyin.");
    }

    private static string CommentBody(string? body) => body?.Trim() is { Length: > 0 and <= 4000 } text
        ? text
        : throw new GecersizGorevException("Yorum 1 ile 4000 karakter arasında olmalıdır.");

    private static DateTime? ParseDueDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!TaskDueDateModelBinder.TryParse(value, out var date) || date.Year is < 1900 or > 9998)
            throw new GecersizGorevException("1900 ile 9998 arasında GG.AA.YYYY biçiminde bir tarih girin.");
        return TaskDates.ToUtc(date);
    }

    private static GecersizGorevException InvalidField() => new("Lütfen geçerli bir görev alanı ve değer girin.");

    private static string NotificationText(TaskNotificationKind kind) => kind switch
    {
        TaskNotificationKind.Assignment => "Görevi size atadı.",
        TaskNotificationKind.Mention => "Bir yorumda sizden bahsetti.",
        TaskNotificationKind.Comment => "Göreve yorum ekledi.",
        _ => "Takip ettiğiniz görevi güncelledi."
    };
}
