using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Services;

internal static class TaskAudit
{
    internal sealed record Values(string Title, string Description, Priority Priority,
        Status Status, DateTime? DueDate, string? AssigneeId, TaskKind Kind)
    {
        public static Values From(TaskItem task) =>
            new(task.Title, task.Description, task.Priority, task.Status, task.DueDate, task.AssigneeId, task.Kind);
    }

    public static void Created(WorkFlowDbContext db, TaskItem task, string actor)
    {
        task.AdvanceVersion();
        Add(db, task.Id, actor, "Görev oluşturuldu", "Başlık", null, task.Title);
        Notify(db, task, actor, includeFollowers: false, assignee: task.AssigneeId);
    }

    public static void Changed(WorkFlowDbContext db, TaskItem task, string actor, Values before)
    {
        var after = Values.From(task);
        if (before == after) return;
        task.AdvanceVersion();
        Track("Başlık", before.Title, after.Title);
        Track("Açıklama", before.Description, after.Description);
        Track("Öncelik", PriorityName(before.Priority), PriorityName(after.Priority));
        Track("Durum", StatusName(before.Status), StatusName(after.Status));
        Track("Tür", KindName(before.Kind), KindName(after.Kind));
        Track("Son teslim tarihi", DateName(before.DueDate), DateName(after.DueDate));
        var assignmentChanged = before.AssigneeId != after.AssigneeId;
        if (assignmentChanged)
        {
            var ids = new[] { before.AssigneeId, after.AssigneeId }.OfType<string>().ToArray();
            var names = db.Users.Where(user => ids.Contains(user.Id))
                .ToDictionary(user => user.Id, user => user.DisplayName ?? user.UserName ?? "Kullanıcı");
            string Name(string? id) => id is null ? "Atanmamış" : names.GetValueOrDefault(id, "Kullanıcı");
            Add(db, task.Id, actor, "Görev güncellendi", "Sorumlu", Name(before.AssigneeId), Name(after.AssigneeId));
        }
        Notify(db, task, actor, includeFollowers: true, assignee: assignmentChanged ? after.AssigneeId : null);

        void Track(string field, string? oldValue, string? newValue)
        {
            if (oldValue != newValue) Add(db, task.Id, actor, "Görev güncellendi", field, oldValue, newValue);
        }
    }

    public static void Add(WorkFlowDbContext db, Guid taskId, string actor, string action, string field,
        string? previous, string? current)
    {
        db.TaskActivities.Add(new TaskActivity
        {
            TaskId = taskId, ActorId = actor, Action = action, Field = field,
            PreviousValue = previous, NewValue = current, CreatedAtUtc = DateTime.UtcNow
        });
    }

    public static void Notify(WorkFlowDbContext db, TaskItem task, string actor, bool includeFollowers,
        string? assignee = null, IReadOnlyCollection<string>? mentions = null, bool comment = false)
    {
        var recipients = new Dictionary<string, TaskNotificationKind>();
        if (includeFollowers)
        {
            var followers = db.TaskFollowers.Where(follower => follower.TaskId == task.Id)
                .Where(follower => db.ProjectMembers.Any(member => member.ProjectId == task.ProjectId &&
                    member.UserId == follower.UserId)).Select(follower => follower.UserId);
            foreach (var follower in followers)
                recipients[follower] = comment ? TaskNotificationKind.Comment : TaskNotificationKind.Update;
        }
        if (comment)
        {
            var participants = new[] { task.OwnerId, task.AssigneeId }.OfType<string>().ToArray();
            var accepted = db.ProjectMembers.Where(member => member.ProjectId == task.ProjectId &&
                member.UserId != actor && participants.Contains(member.UserId)).Select(member => member.UserId);
            foreach (var participant in accepted) recipients[participant] = TaskNotificationKind.Comment;
        }
        if (mentions is not null)
            foreach (var mention in mentions) recipients[mention] = TaskNotificationKind.Mention;
        if (assignee is not null) recipients[assignee] = TaskNotificationKind.Assignment;
        recipients.Remove(actor);
        if (recipients.Count == 0) return;

        var now = DateTime.UtcNow;
        db.TaskNotifications.AddRange(recipients.Select(recipient => new TaskNotification
        {
            TaskId = task.Id, UserId = recipient.Key, ActorId = actor, Kind = recipient.Value, CreatedAtUtc = now
        }));
    }

    private static string? DateName(DateTime? value) =>
        value.HasValue ? TaskDates.LocalDate(value.Value).ToString("dd.MM.yyyy") : null;

    private static string KindName(TaskKind value) => value switch
    {
        TaskKind.Bug => "Hata",
        TaskKind.Feature => "Özellik",
        TaskKind.Improvement => "İyileştirme",
        _ => "Görev"
    };

    private static string PriorityName(Priority value) => value switch
    {
        Priority.Critical => "Kritik",
        Priority.High => "Yüksek",
        Priority.Low => "Düşük",
        _ => "Normal"
    };

    private static string StatusName(Status value) => value switch
    {
        Status.InProgress => "Devam ediyor",
        Status.Completed => "Tamamlandı",
        _ => "Yapılacak"
    };
}
