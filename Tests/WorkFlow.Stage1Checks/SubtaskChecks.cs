using System.Net;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

internal static class SubtaskChecks
{
    public static async Task<int> Run(TestAuthHost host, Func<WorkFlowDbContext> open)
    {
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Subtask " + message);
            count++;
            Console.WriteLine("PASS: Subtask " + message);
        }
        await using var owner = await TestAccount.Create(open);
        await using var member = await TestAccount.Create(open);
        await using var viewer = await TestAccount.Create(open);
        await using var outsider = await TestAccount.Create(open);
        var marker = "SUB" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        Guid projectId;
        var task = new TaskItem(marker, "Subtask fixture", Priority.Normal, Status.Todo);
        var otherTask = new TaskItem(marker + " other", "", Priority.Normal, Status.Todo);
        using (var db = open())
        {
            projectId = new ProjectService(db, owner).Create(marker, "", marker, "#7864D9", "code").Id;
            db.ProjectMembers.AddRange(
                new ProjectMember { ProjectId = projectId, UserId = member.UserId, Role = ProjectRole.Member },
                new ProjectMember { ProjectId = projectId, UserId = viewer.UserId, Role = ProjectRole.Viewer });
            db.SaveChanges();
            new TaskService(db, owner).GorevEkle(task, projectId);
            new TaskService(db, owner).GorevEkle(otherTask, projectId);
        }
        try
        {
            using var ownerSession = host.CreateSession();
            using var memberSession = host.CreateSession();
            using var viewerSession = host.CreateSession();
            using var outsiderSession = host.CreateSession();
            var tokens = new Dictionary<TestSession, string>();
            foreach (var (session, account) in new[] { (ownerSession, owner), (memberSession, member),
                (viewerSession, viewer), (outsiderSession, outsider) })
            {
                await host.SignIn(session, account);
                tokens[session] = TestAuthHost.Token(await session.Client.GetStringAsync("/Tasks/MyTasks?scope=all"));
            }
            async Task<HttpStatusCode> Post(TestSession session, string action, params (string Key, string Value)[] fields)
            {
                using var response = await session.Client.PostAsync("/Subtasks/" + action,
                    new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", tokens[session]))
                        .Select(pair => new KeyValuePair<string, string>(pair.Item1, pair.Item2))));
                return response.StatusCode;
            }
            var taskId = task.Id.ToString();
            Check(await Post(ownerSession, "Create", ("taskId", taskId), ("title", " ")) == HttpStatusCode.BadRequest,
                "blank title rejected");
            Check(await Post(viewerSession, "Create", ("taskId", taskId), ("title", "Denied")) == HttpStatusCode.NotFound,
                "Viewer cannot create");
            Check(await Post(outsiderSession, "Create", ("taskId", taskId), ("title", "Denied")) == HttpStatusCode.NotFound,
                "outsider cannot create");
            using (var response = await ownerSession.Client.PostAsync("/Subtasks/Create",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["taskId"] = taskId, ["title"] = "CSRF" })))
                Check(response.StatusCode == HttpStatusCode.BadRequest, "create requires antiforgery");
            Check(await Post(memberSession, "Create", ("taskId", taskId), ("title", "  First child  ")) == HttpStatusCode.Redirect,
                "accepted Member creates child");
            Subtask Read()
            {
                using var db = open();
                return db.Set<Subtask>().AsNoTracking().Single(item => item.TaskId == task.Id);
            }
            var child = Read();
            Check(child.Title == "First child" && !child.Completed && child.Id != Guid.Empty,
                "trimmed title and incomplete child persisted");
            foreach (var action in new[] { "Update", "Delete" })
            {
                using var response = await ownerSession.Client.PostAsync("/Subtasks/" + action,
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["taskId"] = taskId, ["id"] = child.Id.ToString(),
                        ["version"] = child.Version.ToString(), ["title"] = "CSRF"
                    }));
                Check(response.StatusCode == HttpStatusCode.BadRequest, action + " requires antiforgery");
            }
            Task<HttpStatusCode> Update(TestSession session, Guid version, string title, bool completed, Guid? parent = null) =>
                Post(session, "Update", ("taskId", (parent ?? task.Id).ToString()), ("id", child.Id.ToString()),
                    ("version", version.ToString()), ("title", title), ("completed", completed.ToString()));
            Check(await Update(ownerSession, child.Version, "Forged parent", false, otherTask.Id) == HttpStatusCode.NotFound,
                "child cannot be changed through another parent");
            Check(await Update(viewerSession, child.Version, "Denied", true) == HttpStatusCode.NotFound,
                "Viewer cannot edit or complete");
            Check(await Update(ownerSession, child.Version, "Edited child", true) == HttpStatusCode.Redirect,
                "owner edits and completes child");
            var completed = Read();
            Check(completed.Completed && completed.Title == "Edited child" && completed.Version != child.Version,
                "completion and new concurrency token persisted");
            Check(await Update(ownerSession, child.Version, "Stale", false) == HttpStatusCode.Conflict,
                "stale update rejected");
            Check(await Post(ownerSession, "Delete", ("taskId", taskId), ("id", child.Id.ToString()),
                ("version", child.Version.ToString())) == HttpStatusCode.Conflict, "stale deletion rejected");
            using (var db = open()) new ProjectService(db, owner).SetArchived(projectId, true);
            Check(await Update(ownerSession, completed.Version, "Archived", false) == HttpStatusCode.NotFound,
                "archived parent rejects changes");
            using (var db = open()) new ProjectService(db, owner).SetArchived(projectId, false);
            Check(await Post(memberSession, "Delete", ("taskId", taskId), ("id", child.Id.ToString()),
                ("version", completed.Version.ToString())) == HttpStatusCode.Redirect, "Member deletes current child");
            using (var db = open()) Check(!db.Set<Subtask>().Any(item => item.TaskId == task.Id), "deletion persisted");
        }
        finally
        {
            using var db = open();
            await db.Tasks.Where(item => item.Id == task.Id || item.Id == otherTask.Id).ExecuteDeleteAsync();
        }
        return count;
    }
}
