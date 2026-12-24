using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Controllers;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;
using WorkFlow.Mvc.ViewModels;

internal static class ProjectReportChecks
{
    public static async Task<int> Run(TestAuthHost host, Func<WorkFlowDbContext> open)
    {
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Report " + message);
            count++;
            Console.WriteLine("PASS: Report " + message);
        }
        await using var owner = await TestAccount.Create(open);
        await using var viewer = await TestAccount.Create(open);
        await using var outsider = await TestAccount.Create(open);
        var marker = "RPT" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        Guid projectId;
        Guid emptyId;
        using (var db = open())
        {
            var projects = new ProjectService(db, owner);
            projectId = projects.Create(marker, "", marker, "#7864D9", "code").Id;
            emptyId = projects.Create(marker + " empty", "", marker + "E", "#7864D9", "code").Id;
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = viewer.UserId, Role = ProjectRole.Viewer });
            db.SaveChanges();
            var tasks = new TaskService(db, owner);
            tasks.GorevEkle(new TaskItem(marker, "", Priority.Critical, Status.Todo), projectId);
            tasks.GorevEkle(new TaskItem(marker, "", Priority.Low, Status.InProgress) { Kind = TaskKind.Bug }, projectId);
            tasks.GorevEkle(new TaskItem(marker, "", Priority.Low, Status.Completed) { Kind = TaskKind.Feature }, projectId);
        }
        try
        {
            using (var db = open())
            {
                var controller = new ProjectReportsController(db, owner, new ProjectService(db, owner));
                var result = await controller.Index(projectId) as ViewResult;
                var model = result?.Model as ProjectReportViewModel;
                Check(model is not null && model.Counts.Sum(row => row.Count) == 3, "aggregate includes all project tasks");
                Check(model!.Counts.Where(row => row.Status == Status.Completed).Sum(row => row.Count) == 1,
                    "completed count is exact");
                Check(model.Counts.Where(row => row.Priority == Priority.Low).Sum(row => row.Count) == 2,
                    "priority distribution is exact");
                Check(model.Counts.Where(row => row.Kind == TaskKind.Bug).Sum(row => row.Count) == 1,
                    "kind distribution is exact");
                var empty = (await controller.Index(emptyId) as ViewResult)?.Model as ProjectReportViewModel;
                Check(empty is not null && empty.Counts.Sum(row => row.Count) == 0, "empty project excludes other projects");
            }
            using var viewerSession = host.CreateSession();
            using var outsiderSession = host.CreateSession();
            await host.SignIn(viewerSession, viewer);
            await host.SignIn(outsiderSession, outsider);
            using (var response = await viewerSession.Client.GetAsync("/ProjectReports/Index/" + projectId))
            {
                var html = await response.Content.ReadAsStringAsync();
                Check(response.StatusCode == HttpStatusCode.OK && html.Contains("%33"), "Viewer sees completion percentage");
            }
            using (var response = await outsiderSession.Client.GetAsync("/ProjectReports/Index/" + projectId))
                Check(response.StatusCode == HttpStatusCode.NotFound, "outsider cannot read report");
            using (var db = open())
                await db.ProjectMembers.Where(row => row.ProjectId == projectId && row.UserId == viewer.UserId).ExecuteDeleteAsync();
            using (var response = await viewerSession.Client.GetAsync("/ProjectReports/Index/" + projectId))
                Check(response.StatusCode == HttpStatusCode.NotFound, "removed Viewer loses report access");
            using var ownerSession = host.CreateSession();
            await host.SignIn(ownerSession, owner);
            var token = TestAuthHost.Token(await ownerSession.Client.GetStringAsync("/Tasks/Create?projectId=" + projectId));
            var fields = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["Title"] = marker + " HTTP",
                ["Priority"] = "1", ["Status"] = "0", ["Kind"] = "3", ["projectId"] = projectId.ToString()
            };
            using (var response = await ownerSession.Client.PostAsync("/Tasks/Create", new FormUrlEncodedContent(fields)))
                Check(response.StatusCode == HttpStatusCode.Redirect, "normal form creates Improvement");
            TaskItem ReadCreated()
            {
                using var db = open();
                return db.Tasks.AsNoTracking().Single(task => task.ProjectId == projectId && task.Title == marker + " HTTP");
            }
            var created = ReadCreated();
            Check(created.Kind == TaskKind.Improvement, "Improvement persisted");
            fields["Version"] = created.Version.ToString();
            fields["Kind"] = "1";
            using (var response = await ownerSession.Client.PostAsync("/Tasks/Edit/" + created.Id, new FormUrlEncodedContent(fields)))
                Check(response.StatusCode == HttpStatusCode.Redirect, "normal edit changes task kind");
            created = ReadCreated();
            Check(created.Kind == TaskKind.Bug, "updated kind persisted");
            fields["Version"] = created.Version.ToString();
            fields.Remove("Kind");
            using (var response = await ownerSession.Client.PostAsync("/Tasks/Edit/" + created.Id, new FormUrlEncodedContent(fields)))
                Check(response.StatusCode == HttpStatusCode.Redirect && ReadCreated().Kind == TaskKind.Bug,
                    "legacy edit without kind preserves existing value");
            fields["Kind"] = "999";
            fields["Version"] = ReadCreated().Version.ToString();
            using (var response = await ownerSession.Client.PostAsync("/Tasks/Edit/" + created.Id, new FormUrlEncodedContent(fields)))
                Check(response.StatusCode == HttpStatusCode.OK && ReadCreated().Kind == TaskKind.Bug,
                    "invalid kind redisplays form without changing stored value");
            using (var db = open()) new ProjectService(db, owner).SetArchived(projectId, true);
            using (var db = open())
            {
                var controller = new ProjectReportsController(db, owner, new ProjectService(db, owner));
                Check(await controller.Index(projectId) is ViewResult, "archived project report stays readable");
            }
        }
        finally
        {
            using var db = open();
            await db.Tasks.Where(task => task.ProjectId == projectId || task.ProjectId == emptyId).ExecuteDeleteAsync();
        }
        return count;
    }
}
