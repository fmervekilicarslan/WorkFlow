using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

internal static class CollaborationPolicyChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Collaboration policy " + label);
            count++;
            Console.WriteLine("PASS: Collaboration policy " + label);
        }
        foreach (var role in new ProjectRole?[] { null, ProjectRole.Owner, ProjectRole.Admin, ProjectRole.Member, ProjectRole.Viewer })
        {
            var policy = new ProjectPermissions(role);
            var write = role is ProjectRole.Owner or ProjectRole.Admin or ProjectRole.Member;
            Check(policy.CanView == role.HasValue, "private view permission for " + role);
            Check(policy.CanCreateTask == write && policy.CanEditTask == write,
                "separate create and edit permission for " + role);
            Check(policy.CanDeleteTask == write && policy.CanAssignTask == write,
                "separate delete and assign permission for " + role);
            Check(policy.CanManageMembers == (role is ProjectRole.Owner or ProjectRole.Admin),
                "member management permission for " + role);
            Check(policy.CanArchiveProject == (role == ProjectRole.Owner), "Owner-only archival permission for " + role);
            var archived = new ProjectPermissions(role, true);
            Check(archived.CanView == role.HasValue && !archived.CanCreateTask && !archived.CanEditTask
                && !archived.CanDeleteTask && !archived.CanAssignTask && !archived.CanManageMembers,
                "archived project preserves reads and denies task and membership writes for " + role);
        }
        using var db = new WorkFlowDbContext(new DbContextOptionsBuilder<WorkFlowDbContext>()
            .UseNpgsql("Host=localhost;Database=not_connected").Options);
        var service = new TaskService(db, new TestCurrentUser("qa-policy-user"));
        var assigned = service.ListeSorgusu(scope: "assigned").ToQueryString();
        var created = service.ListeSorgusu(scope: "created").ToQueryString();
        var unassigned = service.ListeSorgusu(assigneeId: "unassigned").ToQueryString();
        Check(assigned.Contains("AssigneeId") && assigned.Contains("qa-policy-user"), "assigned scope is filtered by authenticated user in SQL");
        Check(created.Contains("OwnerId") && created.Contains("qa-policy-user"), "creator scope is filtered by authenticated user in SQL");
        Check(unassigned.Contains("\"AssigneeId\" IS NULL"), "unassigned filtering is translated into SQL");
        var invitations = db.Model.FindEntityType(typeof(ProjectInvitation))!;
        Check(invitations.GetIndexes().Any(index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(new[] { "ProjectId", "InviteeId" })
            && index.GetFilter() == "\"Status\" = 0"), "database independently prevents duplicate pending invitations");
        var task = db.Model.FindEntityType(typeof(TaskItem))!;
        Check(task.FindProperty(nameof(TaskItem.AssigneeId)) is { IsNullable: true }
            && task.GetForeignKeys().Any(key => key.Properties.Single().Name == nameof(TaskItem.AssigneeId)),
            "single nullable assignee has a database user foreign key");
        Console.WriteLine($"{count} collaboration policy checks passed. Database was not contacted.");
    }
}
