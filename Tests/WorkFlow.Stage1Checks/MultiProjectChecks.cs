using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

internal static class MultiProjectChecks
{
    public static async Task<int> Run(TestAuthHost host, Func<WorkFlowDbContext> open)
    {
        var count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Multi-project " + label);
            count++; Console.WriteLine("PASS: Multi-project " + label);
        }
        async Task<string> Snapshot()
        {
            using var db = open();
            return JsonSerializer.Serialize(new
            {
                Tasks = await db.Tasks.AsNoTracking().OrderBy(t => t.Id).ToListAsync(),
                Projects = await db.Projects.AsNoTracking().OrderBy(p => p.Id).ToListAsync(),
                Members = await db.ProjectMembers.AsNoTracking().OrderBy(m => m.ProjectId).ThenBy(m => m.UserId)
                    .Select(m => new { m.ProjectId, m.UserId, m.Role }).ToListAsync()
            });
        }
        var original = await Snapshot();
        await using (var a = await TestAccount.Create(open))
        await using (var b = await TestAccount.Create(open))
        {
            var marker = "PROJECT-" + Guid.NewGuid().ToString("N");
            var prefix = "P" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            using var db = open();
            var projects = new ProjectService(db, a);
            var tasks = new TaskService(db, a);
            var project = projects.Create(marker, "Description <script>safe</script>", prefix.ToLowerInvariant(), "#7864d9", "rocket");
            var second = projects.Create(marker + " second", "", prefix + "B", "#228855", "code");
            var foreign = new ProjectService(db, b).Create(marker + " foreign", "", prefix + "C", "#228855", "book");
            try
            {
                Check(project.Code == prefix && project.OwnerId == a.UserId && !project.IsArchived, "create normalizes project code and assigns authenticated owner");
                Check(projects.GetProjects().All(p => p.Id != foreign.Id) && projects.GetProject(foreign.Id) is null, "project queries exclude another user's projects");
                var duplicateRejected = false;
                using (var duplicate = open())
                {
                    try { new ProjectService(duplicate, b).Create("Duplicate", "", prefix.ToLowerInvariant(), "#7864D9", "folder"); }
                    catch (GecersizGorevException) { duplicateRejected = true; }
                }
                Check(duplicateRejected, "duplicate normalized project code is rejected across users");
                var defaults = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
                {
                    using var concurrent = open();
                    return new ProjectService(concurrent, a).GetOrCreateDefault();
                })));
                var otherDefault = new ProjectService(db, b).GetOrCreateDefault();
                Check(defaults.Select(p => p.Id).Distinct().Count() == 1 && defaults.All(p => p.Code == "WF")
                    && otherDefault.Code == "WF" && otherDefault.Id != defaults[0].Id, "concurrent default creation keeps one WF project per owner");
                var wfRejected = false;
                using (var reserved = open())
                {
                    try { new ProjectService(reserved, a).Create("Reserved", "", "wf", "#7864D9", "folder"); }
                    catch (GecersizGorevException) { wfRejected = true; }
                }
                Check(wfRejected, "WF is reserved against nondefault project creation");
                Check(projects.Update(defaults[0].Id, "Görevlerim", "", "wf", "#7864D9", "folder")
                    && projects.GetProject(defaults[0].Id)?.Code == "WF", "default project edit accepts normalized WF without conflicting with another owner");
                var primary = new TaskItem(marker + " primary", "", Priority.Critical, Status.Todo)
                    { DueDate = TaskDates.ToUtc(new DateOnly(2028, 2, 29)) };
                tasks.GorevEkle(primary, project.Id);
                var other = new TaskItem(marker + " other", "", Priority.Normal, Status.Completed);
                tasks.GorevEkle(other, second.Id);
                var legacy = new TaskItem(marker + " default", "", Priority.Normal, Status.Todo);
                tasks.GorevEkle(legacy);
                Check(primary.Code == prefix + "-001" && other.Code == second.Code + "-001", "independent projects begin with their own 001 task codes");
                Check(legacy.Code.StartsWith("WF-") && legacy.ProjectId == projects.GetOrCreateDefault().Id, "omitted project assigns default project and retains WF sequence");
                Check(tasks.TumGorevleriGetir(marker, projectId: project.Id).Single().Id == primary.Id
                    && tasks.SayfaliGorevleriGetir(marker, projectId: second.Id).Items.Single().Id == other.Id,
                    "list and pagination enforce selected project");
                Check(tasks.OzetGetir(project.Id) is { Total: 1, Todo: 1, Completed: 0 }, "project summary counts only selected project");
                Check(tasks.TakvimGorevleriniGetir(primary.DueDate!.Value, primary.DueDate.Value.AddDays(1), projectId: project.Id).Single().Id == primary.Id
                    && tasks.TarihsizGorevleriGetir(projectId: second.Id).Items.Single().Id == other.Id, "dated and undated calendar queries enforce project scope");
                Check(tasks.TumGorevleriGetir(primary.Code.ToLowerInvariant()).Single().Id == primary.Id, "project task code search is case insensitive");
                var jobs = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
                {
                    using var concurrent = open();
                    var task = new TaskItem(marker + " concurrent " + i, "", Priority.Normal, Status.Todo);
                    new TaskService(concurrent, a).GorevEkle(task, project.Id);
                    return task;
                }));
                var created = await Task.WhenAll(jobs);
                Check(created.Select(t => t.CodeNumber).Distinct().Count() == 8 && created.All(t => t.CodeNumber > 1), "concurrent project inserts receive eight unique increasing numbers");
                Check(projects.Update(project.Id, marker + " updated", "Changed <script>safe</script>", prefix + "X", "#123456", "star"), "project metadata can be edited");
                var renamed = new TaskItem(marker + " renamed", "", Priority.Normal, Status.Todo);
                tasks.GorevEkle(renamed, project.Id);
                Check(tasks.GorevGetir(primary.Id)!.Code == primary.Code && renamed.Code.StartsWith(prefix + "-"), "project code edit preserves existing and future permanent task prefix");
                using var session = host.CreateSession(); await host.SignIn(session, a);
                var token = TestAuthHost.Token(await session.Client.GetStringAsync("/Projects/Create"));
                async Task<HttpResponseMessage> Post(string path, Dictionary<string, string> fields, bool csrf = true)
                {
                    if (csrf) fields["__RequestVerificationToken"] = token;
                    return await session.Client.PostAsync(path, new FormUrlEncodedContent(fields));
                }
                Dictionary<string, string> ProjectFields(string name, string code) => new()
                {
                    ["Name"] = name, ["Description"] = "Preserved description", ["Code"] = code,
                    ["Color"] = "#123456", ["Icon"] = "folder", ["OwnerId"] = b.UserId
                };
                using (var invalid = await Post("/Projects/Create", ProjectFields(" ", prefix + "H")))
                {
                    var invalidHtml = WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync());
                    Check(invalid.StatusCode == HttpStatusCode.OK && invalidHtml.Contains("Proje adı boş bırakılamaz.")
                        && invalidHtml.Contains("Preserved description"), "invalid project create retains fields with Turkish feedback");
                }
                using (var create = await Post("/Projects/Create", ProjectFields(marker + " http", prefix + "H")))
                    Check(create.StatusCode == HttpStatusCode.Redirect, "project create succeeds through normal HTTP form");
                using (var read = open())
                {
                    var httpProject = await read.Projects.AsNoTracking().SingleAsync(p => p.Code == prefix + "H");
                    Check(httpProject.OwnerId == a.UserId, "forged project OwnerId is ignored");
                    using var update = await Post("/Projects/Edit/" + httpProject.Id, ProjectFields(marker + " http edited", prefix + "H"));
                    Check(update.StatusCode == HttpStatusCode.Redirect &&
                        (await read.Projects.AsNoTracking().SingleAsync(p => p.Id == httpProject.Id)).Name == marker + " http edited", "project edit persists through HTTP form");
                }
                foreach (var path in new[] { "/Projects/Details/", "/Projects/Edit/", "/Tasks?projectId=", "/Calendar?projectId=", "/Tasks/Create?projectId=" })
                {
                    using var response = await session.Client.GetAsync(path + foreign.Id);
                    Check(response.StatusCode == HttpStatusCode.NotFound, "foreign project rejected at " + path);
                }
                foreach (var path in new[] { "/Tasks?projectId=bad", "/Calendar?projectId=bad", "/Tasks/Create?projectId=bad" })
                {
                    using var response = await session.Client.GetAsync(path);
                    Check(response.StatusCode == HttpStatusCode.NotFound, "malformed project scope rejected at " + path);
                }
                foreach (var action in new[] { "Archive", "Restore", "Edit" })
                {
                    using var response = await Post("/Projects/" + action + "/" + foreign.Id, new());
                    Check(response.StatusCode == HttpStatusCode.NotFound, "foreign project mutation rejected for " + action);
                }
                foreach (var action in new[] { "Create", "Edit/" + project.Id, "Archive/" + project.Id, "Restore/" + project.Id })
                {
                    using var response = await Post("/Projects/" + action, new(), csrf: false);
                    Check(response.StatusCode == HttpStatusCode.BadRequest, "project antiforgery enforced for " + action);
                }
                var protectedBefore = await Snapshot();
                using (var response = await Post("/Tasks/Create", new() { ["ProjectId"] = foreign.Id.ToString(), ["Title"] = marker + " forged", ["Priority"] = "1", ["Status"] = "0" }))
                    Check(response.StatusCode == HttpStatusCode.NotFound, "forged task project is rejected");
                Check(await Snapshot() == protectedBefore, "rejected foreign project writes preserve every task and project");
                var html = await session.Client.GetStringAsync("/Projects/Details/" + project.Id);
                Check(html.Contains("&lt;script&gt;safe&lt;/script&gt;") && !html.Contains("<script>safe</script>"), "project description is HTML encoded");
                if (Environment.GetEnvironmentVariable("WORKFLOW_BROWSER_CHECKS") == "1")
                {
                    var start = new ProcessStartInfo("powershell") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Directory.GetCurrentDirectory(), "Tests", "ProjectBrowserChecks.ps1"), "-BaseUrl", host.BaseUri.ToString().TrimEnd('/'), "-ProjectId", project.Id.ToString(), "-TaskId", primary.Id.ToString(), "-OtherTaskId", other.Id.ToString() }) start.ArgumentList.Add(argument);
                    host.ConfigureBrowser(start, session);
                    using var process = Process.Start(start)!;
                    var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync(); var stdout = await output; Console.Write(stdout);
                    if (process.ExitCode != 0) throw new InvalidOperationException("Project browser checks failed: " + await errors);
                    count += Regex.Matches(stdout, "(?m)^PASS:").Count;
                }
                using (var createTask = await Post("/Tasks/Create", new()
                {
                    ["ProjectId"] = project.Id.ToString(), ["ReturnProjectId"] = project.Id.ToString(), ["ReturnView"] = "board",
                    ["Title"] = marker + " scoped HTTP task", ["Priority"] = "3", ["Status"] = "1", ["OwnerId"] = b.UserId
                }))
                {
                    var target = createTask.Headers.Location?.ToString() ?? "";
                    Check(createTask.StatusCode == HttpStatusCode.Redirect && target.Contains("view=board")
                        && target.Contains("projectId=" + project.Id), "scoped HTTP task create returns to the selected project board");
                    using var read = open();
                    var createdTask = await read.Tasks.AsNoTracking().SingleAsync(t => t.Title == marker + " scoped HTTP task");
                    Check(createdTask.ProjectId == project.Id && createdTask.OwnerId == a.UserId && createdTask.TaskCodePrefix == prefix
                        && createdTask.Status == Status.InProgress, "scoped HTTP create persists authorized project, owner, prefix and status");
                }
                using (var archive = await Post("/Projects/Archive/" + project.Id, new()))
                    Check(archive.StatusCode == HttpStatusCode.Redirect, "archive succeeds through authenticated POST");
                Check(tasks.TumGorevleriGetir(marker).All(t => t.ProjectId != project.Id)
                    && tasks.TumGorevleriGetir(marker, projectId: project.Id).Any(t => t.Id == primary.Id), "all tasks omit archived project while scoped historical tasks remain readable");
                var archivedBefore = await Snapshot();
                foreach (var (path, fields) in new[]
                {
                    ("/Tasks/Create", new Dictionary<string,string> { ["ProjectId"] = project.Id.ToString(), ["Title"] = marker + " archived", ["Priority"] = "1", ["Status"] = "0" }),
                    ("/Tasks/Edit/" + primary.Id, new Dictionary<string,string> { ["Title"] = "forged archived edit", ["Priority"] = "1", ["Status"] = "0" }),
                    ("/Tasks/Delete", new Dictionary<string,string> { ["gorevId"] = primary.Id.ToString() }),
                    ("/Tasks/UpdateStatus", new Dictionary<string,string> { ["gorevId"] = primary.Id.ToString(), ["yeniDurum"] = "2" }),
                    ("/Tasks/UpdateBoardStatus", new Dictionary<string,string> { ["gorevId"] = primary.Id.ToString(), ["yeniDurum"] = "2" })
                })
                {
                    using var response = await Post(path, fields);
                    Check(response.StatusCode == HttpStatusCode.NotFound, "archived project rejects task mutation " + path);
                }
                Check(await Snapshot() == archivedBefore, "all archived project task fields survive rejected writes");
                using (var restore = await Post("/Projects/Restore/" + project.Id, new()))
                    Check(restore.StatusCode == HttpStatusCode.Redirect && tasks.TumGorevleriGetir(marker).Any(t => t.Id == primary.Id), "restore returns tasks to all-project view");
            }
            finally
            {
                using var cleanup = open();
                await cleanup.Tasks.Where(t => (t.OwnerId == a.UserId || t.OwnerId == b.UserId) && t.Title.StartsWith(marker)).ExecuteDeleteAsync();
            }
        }
        Check(await Snapshot() == original, "owned task, project and membership fixtures cleaned with all original fields preserved");
        return count;
    }
}
