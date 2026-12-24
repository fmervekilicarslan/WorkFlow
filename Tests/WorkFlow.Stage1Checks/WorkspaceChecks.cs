using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

internal static class WorkspaceChecks
{
    public static async Task RunFocused()
    {
        var connection = await TestDatabase.VerifiedConnection();
        WorkFlowDbContext Open() => new(new DbContextOptionsBuilder<WorkFlowDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
        using (var db = Open())
            if ((await db.Database.GetPendingMigrationsAsync()).Any())
                throw new InvalidOperationException("Workspace checks require the migrated isolated database.");
        await using var host = await TestAuthHost.Start(connection.ConnectionString);
        Console.WriteLine($"{await Run(host, Open)} workspace checks passed.");
    }

    public static async Task<int> Run(TestAuthHost host, Func<WorkFlowDbContext> open)
    {
        var count = 0;
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException("Workspace " + description);
            count++;
            Console.WriteLine("PASS: Workspace " + description);
        }
        T Read<T>(Func<WorkFlowDbContext, T> query)
        {
            using var db = open();
            return query(db);
        }
        const string BaselineSql = """
            SELECT md5(jsonb_build_object(
                'tasks',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "Tasks" x),
                'projects',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "Projects" x),
                'members',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "ProjectId","UserId") FROM "ProjectMembers" x),
                'users',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "AspNetUsers" x),
                'activity',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskActivities" x),
                'comments',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskComments" x),
                'followers',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "TaskId","UserId") FROM "TaskFollowers" x),
                'files',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskAttachments" x),
                'notes',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskNotifications" x))::text) AS "Value"
            """;
        var baseline = Read(db => db.Database.SqlQueryRaw<string>(BaselineSql).Single());
        await using (var owner = await TestAccount.Create(open))
        await using (var member = await TestAccount.Create(open))
        await using (var viewer = await TestAccount.Create(open))
        await using (var outsider = await TestAccount.Create(open))
        {
            var marker = "WS-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            Guid projectId;
            using (var db = open())
            {
                projectId = new ProjectService(db, owner).Create(marker, "", marker.Replace("-", ""), "#7864D9", "code").Id;
                db.ProjectMembers.AddRange(
                    new ProjectMember { ProjectId = projectId, UserId = member.UserId, Role = ProjectRole.Member },
                    new ProjectMember { ProjectId = projectId, UserId = viewer.UserId, Role = ProjectRole.Viewer });
                db.Users.Single(user => user.Id == member.UserId).DisplayName = "Workspace Member";
                db.Users.Single(user => user.Id == outsider.UserId).DisplayName = "Workspace Outsider";
                db.SaveChanges();
            }
            var task = new TaskItem(marker + " Task", "Workspace fixture", Priority.Normal, Status.Todo);
            try
            {
                using (var db = open()) new TaskService(db, owner).GorevEkle(task, projectId);
                var id = task.Id.ToString();
                var details = "/Tasks/Details/" + id;
                using var ownerSession = host.CreateSession();
                using var memberSession = host.CreateSession();
                using var viewerSession = host.CreateSession();
                using var outsiderSession = host.CreateSession();
                var tokens = new Dictionary<TestSession, string>();
                foreach (var (session, account) in new[]
                {
                    (ownerSession, owner), (memberSession, member), (viewerSession, viewer), (outsiderSession, outsider)
                })
                {
                    await host.SignIn(session, account);
                    tokens[session] = TestAuthHost.Token(await session.Client.GetStringAsync("/Tasks/MyTasks?scope=all"));
                }
                async Task<HttpStatusCode> Post(TestSession session, string action, params (string Key, string Value)[] fields)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, action);
                    request.Headers.Accept.ParseAdd("application/json");
                    request.Content = new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", tokens[session]))
                        .Select(pair => new KeyValuePair<string, string>(pair.Item1, pair.Item2)));
                    using var response = await session.Client.SendAsync(request);
                    return response.StatusCode;
                }
                Task<HttpStatusCode> Edit(TestSession session, Guid version, string field, string value) =>
                    Post(session, "/TaskWorkspace/EditField", ("id", id), ("version", version.ToString()), ("field", field), ("value", value));
                TaskItem Latest() => Read(db => db.Tasks.AsNoTracking().Single(item => item.Id == task.Id));

                Check((await ownerSession.Client.GetStringAsync(details)).Contains("data-task-workspace"), "normal detail page exposes workspace");
                Check((await viewerSession.Client.GetStringAsync(details)).Contains(marker), "accepted Viewer can read");
                using (var missing = await outsiderSession.Client.GetAsync(details))
                    Check(missing.StatusCode == HttpStatusCode.NotFound, "outsider cannot read the workspace");
                Check(await Edit(viewerSession, task.Version, "title", "Denied") == HttpStatusCode.Forbidden, "Viewer cannot edit");
                Check(await Post(outsiderSession, "/TaskWorkspace/AddComment", ("id", id), ("body", "Denied")) == HttpStatusCode.NotFound,
                    "outsider cannot comment");
                using (var unsigned = await ownerSession.Client.PostAsync("/TaskWorkspace/SetFollowing",
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = id, ["follow"] = "true" })))
                    Check(unsigned.StatusCode == HttpStatusCode.BadRequest, "write requires antiforgery");
                Check(await Post(viewerSession, "/TaskWorkspace/SetFollowing", ("id", id), ("follow", "true")) == HttpStatusCode.Forbidden,
                    "Viewer cannot follow");
                Check(await Post(memberSession, "/TaskWorkspace/SetFollowing", ("id", id), ("follow", "true")) == HttpStatusCode.OK &&
                    await Post(memberSession, "/TaskWorkspace/SetFollowing", ("id", id), ("follow", "true")) == HttpStatusCode.OK &&
                    Read(db => db.TaskFollowers.Count(item => item.TaskId == task.Id && item.UserId == member.UserId)) == 1,
                    "follow is idempotent for an accepted Member");

                var version = Latest().Version;
                var races = await Task.WhenAll(Edit(ownerSession, version, "title", marker + " one"),
                    Edit(memberSession, version, "title", marker + " two"));
                Check(races.Count(result => result == HttpStatusCode.OK) == 1 &&
                    races.Count(result => result == HttpStatusCode.Conflict) == 1, "simultaneous stale revision does not overwrite");
                var winning = Latest();
                Check(winning.Version != version && Read(db => db.TaskActivities.Any(item => item.TaskId == task.Id &&
                    item.Field == "Başlık" && item.PreviousValue == task.Title && item.NewValue == winning.Title)),
                    "activity stores actor, prior and next task value");
                Check(await Edit(ownerSession, winning.Version, "title", " ") == HttpStatusCode.BadRequest &&
                    Latest().Title == winning.Title && Latest().Version == winning.Version, "invalid inline value leaves task and version unchanged");
                Check(await Edit(ownerSession, winning.Version, "dueDate", "29.02.2028") == HttpStatusCode.OK &&
                    Latest().DueDate == TaskDates.ToUtc(new DateOnly(2028, 2, 29)), "Turkish date form maps to Istanbul day");
                Check(await Edit(ownerSession, Latest().Version, "assignee", outsider.UserId) == HttpStatusCode.BadRequest &&
                    Latest().AssigneeId is null, "inline picker cannot assign outside project");
                Check(await Edit(ownerSession, Latest().Version, "assignee", member.UserId) == HttpStatusCode.OK &&
                    Latest().AssigneeId == member.UserId && Latest().OwnerId == owner.UserId, "assignment preserves creator");
                using (var db = open()) new TaskService(db, member).GorevDurumunuGuncelle(task.Id, Status.InProgress);
                Check(Read(db => db.TaskActivities.Any(item => item.TaskId == task.Id && item.Field == "Durum" &&
                    item.ActorId == member.UserId && item.CreatedAtUtc != default && item.PreviousValue == "Yapılacak" &&
                    item.NewValue == "Devam ediyor")), "existing status operation appends dated actor history");

                const string commentText = "Safe literal <strong>example</strong> @Workspace Member @Workspace Outsider";
                Check(await Post(ownerSession, "/TaskWorkspace/AddComment", ("id", id), ("body", commentText),
                    ("mentionIds", member.UserId), ("mentionIds", outsider.UserId)) == HttpStatusCode.OK, "comment saves with accepted mentions");
                var comment = Read(db => db.TaskComments.AsNoTracking().Single(item => item.TaskId == task.Id));
                Check(comment.MentionIds.SequenceEqual([member.UserId]) && !Read(db => db.TaskNotifications.Any(note =>
                    note.TaskId == task.Id && note.UserId == outsider.UserId)), "mention ID is scoped to accepted membership");
                var html = await viewerSession.Client.GetStringAsync(details);
                Check(html.Contains("&lt;strong&gt;example&lt;/strong&gt;") && !html.Contains("<strong>example</strong>"),
                    "comment body is rendered as text");
                Check(await Post(memberSession, "/TaskWorkspace/EditComment", ("id", id), ("commentId", comment.Id.ToString()),
                    ("version", comment.Version.ToString()), ("body", "Wrong author")) == HttpStatusCode.Forbidden, "other member cannot edit comment");
                Check(await Post(ownerSession, "/TaskWorkspace/EditComment", ("id", id), ("commentId", comment.Id.ToString()),
                    ("version", comment.Version.ToString()), ("body", "Edited")) == HttpStatusCode.OK, "author can edit comment");
                Check(await Post(ownerSession, "/TaskWorkspace/DeleteComment", ("id", id), ("commentId", comment.Id.ToString()),
                    ("version", comment.Version.ToString())) == HttpStatusCode.Conflict, "stale comment deletion does not remove edited comment");
                var edited = Read(db => db.TaskComments.AsNoTracking().Single(item => item.Id == comment.Id));
                Check(edited.Body == "Edited" && edited.EditedAtUtc.HasValue &&
                    await Post(ownerSession, "/TaskWorkspace/DeleteComment", ("id", id), ("commentId", comment.Id.ToString()),
                        ("version", edited.Version.ToString())) == HttpStatusCode.OK &&
                    !Read(db => db.TaskComments.Any(item => item.Id == comment.Id)), "author deletes own comment with current revision");

                async Task<HttpStatusCode> Upload(TestSession session, string name, byte[] bytes, string contentType)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/TaskWorkspace/Upload");
                    request.Headers.Accept.ParseAdd("application/json");
                    using var body = new MultipartFormDataContent();
                    body.Add(new StringContent(id), "id");
                    body.Add(new StringContent(tokens[session]), "__RequestVerificationToken");
                    var payload = new ByteArrayContent(bytes);
                    payload.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                    body.Add(payload, "file", name);
                    request.Content = body;
                    using var response = await session.Client.SendAsync(request);
                    return response.StatusCode;
                }
                Check(await Upload(ownerSession, "fake.png", Encoding.UTF8.GetBytes("text"), "image/png") == HttpStatusCode.BadRequest,
                    "image content is verified rather than trusting MIME or extension");
                Check(await Upload(ownerSession, "invalid.txt", [0, 192, 255], "text/plain") == HttpStatusCode.BadRequest,
                    "binary bytes do not pass the UTF-8 text allowlist");
                Check(await Upload(ownerSession, "oversized.txt", new byte[5 * 1024 * 1024 + 1], "text/plain") == HttpStatusCode.BadRequest,
                    "file size is rejected before content decoding");
                Check(await Upload(viewerSession, "viewer.txt", [65], "text/plain") == HttpStatusCode.Forbidden,
                    "Viewer cannot upload");
                Check(await Upload(ownerSession, "notes.txt", Encoding.UTF8.GetBytes("Safe text"), "text/plain") == HttpStatusCode.OK,
                    "safe text file uploads");
                using (var surface = SKSurface.Create(new SKImageInfo(12, 12)))
                {
                    surface.Canvas.Clear(SKColors.CornflowerBlue);
                    using var image = surface.Snapshot();
                    using var png = image.Encode(SKEncodedImageFormat.Png, 90);
                    Check(await Upload(ownerSession, "snapshot.png", png.ToArray(), "image/png") == HttpStatusCode.OK,
                        "real image uploads through decoder and normalizer");
                }
                var attachments = Read(db => db.TaskAttachments.AsNoTracking().Where(item => item.TaskId == task.Id).ToList());
                var imageId = attachments.Single(item => item.ContentType == "image/png").Id;
                var textId = attachments.Single(item => item.ContentType == "text/plain").Id;
                using (var preview = await viewerSession.Client.GetAsync($"/TaskWorkspace/Download/{imageId}?preview=true"))
                    Check(preview.StatusCode == HttpStatusCode.OK && preview.Content.Headers.ContentType?.MediaType == "image/png" &&
                        preview.Content.Headers.ContentDisposition is null && preview.Headers.CacheControl?.NoStore == true &&
                        preview.Headers.TryGetValues("X-Content-Type-Options", out var policy) && policy.Contains("nosniff"),
                        "Viewer can preview only a scoped safe image response");
                using (var download = await memberSession.Client.GetAsync($"/TaskWorkspace/Download/{textId}?preview=true"))
                    Check(download.StatusCode == HttpStatusCode.OK && download.Content.Headers.ContentDisposition?.DispositionType == "attachment",
                        "text is always downloaded as attachment");
                using (var denied = await outsiderSession.Client.GetAsync($"/TaskWorkspace/Download/{imageId}"))
                    Check(denied.StatusCode == HttpStatusCode.NotFound, "outsider cannot download a known file ID");
                Check(await Post(memberSession, "/TaskWorkspace/RemoveAttachment", ("id", id), ("attachmentId", imageId.ToString())) ==
                    HttpStatusCode.Forbidden, "member cannot remove another member's attachment");
                Check(await Post(ownerSession, "/TaskWorkspace/RemoveAttachment", ("id", id), ("attachmentId", textId.ToString())) ==
                    HttpStatusCode.OK && !Read(db => db.TaskAttachments.Any(item => item.Id == textId)), "authorized removal clears stored file");

                var notes = Read(db => db.TaskNotifications.AsNoTracking().Where(item => item.TaskId == task.Id &&
                    item.UserId == member.UserId).ToList());
                Check(notes.Select(note => note.Kind).Distinct().Count() == 3, "inbox receives assignment, mention and followed task updates");
                var notification = notes.First();
                Check((await memberSession.Client.GetStringAsync("/Notifications")).Contains(marker), "only recipient sees task notifications");
                Check(!(await outsiderSession.Client.GetStringAsync("/Notifications")).Contains(marker) &&
                    await Post(outsiderSession, "/Notifications/MarkRead", ("id", notification.Id.ToString())) == HttpStatusCode.NotFound,
                    "other users cannot read or mark the recipient's record");
                Check(await Post(memberSession, "/Notifications/MarkRead", ("id", notification.Id.ToString())) == HttpStatusCode.Redirect &&
                    Read(db => db.TaskNotifications.Single(item => item.Id == notification.Id).ReadAtUtc.HasValue), "recipient marks notification read");

                using (var quick = await ownerSession.Client.GetAsync($"/Tasks/QuickCreate?projectId={projectId}"))
                    Check(quick.StatusCode == HttpStatusCode.OK && (await quick.Content.ReadAsStringAsync()).Contains("data-quick-create-form"), "quick form renders for project");
                Check(await Post(ownerSession, "/Tasks/Create?quick=true", ("ProjectId", projectId.ToString()), ("Title", ""),
                    ("Status", "0"), ("Priority", "3")) == HttpStatusCode.UnprocessableEntity, "invalid quick form returns modal form validation");
                Check(await Post(ownerSession, "/Tasks/Create?quick=true", ("ProjectId", projectId.ToString()), ("Title", marker + " Quick"),
                    ("Status", "0"), ("Priority", "3"), ("DueDate", "31.12.2028")) == HttpStatusCode.OK &&
                    Read(db => db.Tasks.Any(item => item.ProjectId == projectId && item.Title == marker + " Quick" &&
                        item.DueDate == TaskDates.ToUtc(new DateOnly(2028, 12, 31)))), "valid quick form keeps project and date");

                if (Environment.GetEnvironmentVariable("WORKFLOW_BROWSER_CHECKS") == "1")
                {
                    count += await Browser(host, ownerSession, viewerSession, projectId, task.Id, owner.UserId);
                    Check(Read(db => db.Tasks.Any(item => item.ProjectId == projectId && item.Title == "QA modal task" &&
                        item.Kind == TaskKind.Bug && item.Priority == Priority.Critical &&
                        item.DueDate == TaskDates.ToUtc(new DateOnly(2028, 12, 31)))),
                        "browser modal persists selected task kind priority and date");
                }

                Check(await Post(memberSession, "/TaskWorkspace/SetFollowing", ("id", id), ("follow", "false")) == HttpStatusCode.OK &&
                    !Read(db => db.TaskFollowers.Any(item => item.TaskId == task.Id && item.UserId == member.UserId)), "member can unfollow");
                Check(await Post(memberSession, "/TaskWorkspace/SetFollowing", ("id", id), ("follow", "true")) == HttpStatusCode.OK, "member can re-follow");
                using (var db = open())
                    Check(new CollaborationService(db, owner).RemoveMember(projectId, member.UserId), "owner removes accepted member");
                Check(Latest().AssigneeId is null && Latest().OwnerId == owner.UserId &&
                    !Read(db => db.TaskFollowers.Any(item => item.TaskId == task.Id && item.UserId == member.UserId)) &&
                    !Read(db => db.TaskNotifications.Any(item => item.TaskId == task.Id && item.UserId == member.UserId)),
                    "membership removal revokes assignment, followers and inbox access");
                using (var removed = await memberSession.Client.GetAsync($"/TaskWorkspace/Download/{imageId}"))
                    Check(removed.StatusCode == HttpStatusCode.NotFound &&
                        await Post(memberSession, "/TaskWorkspace/AddComment", ("id", id), ("body", "Denied")) == HttpStatusCode.NotFound,
                        "former member loses file and comment access");
                using (var db = open()) new ProjectService(db, owner).SetArchived(projectId, true);
                Check(await Post(ownerSession, "/TaskWorkspace/AddComment", ("id", id), ("body", "Archived")) == HttpStatusCode.Forbidden &&
                    (await ownerSession.Client.GetStringAsync(details)).Contains(marker), "archived workspace stays readable without writes");
            }
            finally
            {
                using var cleanup = open();
                await cleanup.Tasks.Where(item => item.ProjectId == projectId).ExecuteDeleteAsync();
            }
        }
        Check(Read(db => db.Database.SqlQueryRaw<string>(BaselineSql).Single()) == baseline,
            "workspace fixtures cleaned with original data and files preserved");
        return count;
    }

    private static async Task<int> Browser(TestAuthHost host, TestSession owner, TestSession viewer,
        Guid projectId, Guid taskId, string userId)
    {
        var start = new ProcessStartInfo("powershell")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(Directory.GetCurrentDirectory(), "Tests", "TaskWorkspaceBrowserChecks.ps1"),
            "-BaseUrl", host.BaseUri.ToString().TrimEnd('/'), "-ProjectId", projectId.ToString(),
            "-TaskId", taskId.ToString(), "-CurrentUserId", userId })
            start.ArgumentList.Add(argument);
        host.ConfigureBrowser(start, owner);
        start.Environment["WORKFLOW_BROWSER_VIEWER_COOKIE"] =
            viewer.Cookies.GetCookies(host.BaseUri)[".WorkFlow.Identity"]!.Value;
        using var browser = Process.Start(start) ?? throw new InvalidOperationException("Workspace browser could not start.");
        var output = browser.StandardOutput.ReadToEndAsync();
        var error = browser.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await browser.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!browser.HasExited) browser.Kill(true);
            throw new InvalidOperationException("Workspace browser checks timed out.");
        }
        var result = await output;
        Console.Write(result);
        if (browser.ExitCode != 0) throw new InvalidOperationException("Workspace browser checks failed: " + await error);
        return Regex.Matches(result, @"(?m)^PASS: Task workspace browser ").Count;
    }
}
