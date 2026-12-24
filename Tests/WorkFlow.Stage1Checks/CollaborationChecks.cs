using System.Net;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

internal static class CollaborationChecks
{
    public static async Task RunFocused()
    {
        var connection = await TestDatabase.VerifiedConnection();
        WorkFlowDbContext Open() => new(new DbContextOptionsBuilder<WorkFlowDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
        using (var db = Open())
            if ((await db.Database.GetPendingMigrationsAsync()).Any())
                throw new InvalidOperationException("Collaboration checks require the existing migrated isolated schema.");
        await using var host = await TestAuthHost.Start(connection.ConnectionString);
        Console.WriteLine($"{await Run(host, Open)} collaboration checks passed.");
    }

    public static async Task<int> Run(TestAuthHost host, Func<WorkFlowDbContext> open)
    {
        var count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Collaboration " + label);
            count++;
            Console.WriteLine("PASS: Collaboration " + label);
        }
        bool Allowed(Func<CollaborationService, bool> action, TestAccount user)
        {
            using var db = open();
            try { return action(new CollaborationService(db, user)); }
            catch (GecersizGorevException) { return false; }
        }
        bool InviteAllowed(Guid projectId, TestAccount user, string email, ProjectRole role)
        {
            using var db = open();
            try { new CollaborationService(db, user).Invite(projectId, email, role); return true; }
            catch (GecersizGorevException) { return false; }
        }
        bool Assign(Guid taskId, string? assigneeId, TestAccount user)
        {
            using var db = open();
            try { return new TaskService(db, user).Assign(taskId, assigneeId); }
            catch (GecersizGorevException) { return false; }
        }
        async Task<string> Snapshot()
        {
            using var db = open();
            return await db.Database.SqlQueryRaw<string>("""
                SELECT jsonb_build_object(
                  'tasks',(SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY "Id"),'[]') FROM "Tasks" t),
                  'projects',(SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY "Id"),'[]') FROM "Projects" p),
                  'members',(SELECT COALESCE(jsonb_agg(to_jsonb(m) ORDER BY "ProjectId","UserId"),'[]') FROM "ProjectMembers" m),
                  'invitations',(SELECT COALESCE(jsonb_agg(to_jsonb(i) ORDER BY "Id"),'[]') FROM "ProjectInvitations" i)
                )::text AS "Value"
                """).SingleAsync();
        }
        var baseline = await Snapshot();
        await using (var owner = await TestAccount.Create(open))
        await using (var admin = await TestAccount.Create(open))
        await using (var member = await TestAccount.Create(open))
        await using (var viewer = await TestAccount.Create(open))
        await using (var outsider = await TestAccount.Create(open))
        {
            var accounts = new[] { owner, admin, member, viewer, outsider };
            var marker = "COLLAB-" + Guid.NewGuid().ToString("N");
            using (var db = open())
            {
                var memberUser = await db.Users.SingleAsync(user => user.Id == member.UserId);
                memberUser.DisplayName = "Shared Test Member";
                using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(12, 12));
                surface.Canvas.Clear(SkiaSharp.SKColors.CornflowerBlue);
                using var image = surface.Snapshot();
                using var jpeg = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
                memberUser.PhotoData = jpeg.ToArray();
                memberUser.PhotoKey = Guid.NewGuid();
                await db.SaveChangesAsync();
            }
            Guid projectId;
            using (var db = open())
            {
                var project = new ProjectService(db, owner).Create(marker, "Private collaboration", "C" + Guid.NewGuid().ToString("N")[..10], "#7864D9", "folder");
                projectId = project.Id;
            }
            try
            {
                using (var db = open())
                {
                    Check(await db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == owner.UserId && m.Role == ProjectRole.Owner), "new project has an Owner membership");
                    Check(new ProjectService(db, outsider).GetProject(projectId) is null && new TaskService(db, outsider).TumGorevleriGetir(projectId: projectId).Count == 0, "private project and tasks are hidden from outsiders");
                }
                foreach (var (user, role) in new[] { (admin, ProjectRole.Admin), (member, ProjectRole.Member), (viewer, ProjectRole.Viewer) })
                {
                    Guid inviteId;
                    using (var db = open())
                    {
                        var invitation = new CollaborationService(db, owner).Invite(projectId, "  " + user.Email.ToUpperInvariant() + "  ", role);
                        inviteId = invitation.Id;
                        Check(invitation.Status == InvitationStatus.Pending, "normalized email invitation starts pending for " + role);
                    }
                    using (var db = open())
                    {
                        Check(new ProjectService(db, user).GetProject(projectId) is null && !await db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == user.UserId), "pending invitation grants no access for " + role);
                        Check(new CollaborationService(db, user).GetMyInvitations().Any(i => i.Id == inviteId), "recipient sees in-app invitation for " + role);
                    }
                    Check(!InviteAllowed(projectId, owner, user.Email, role), "duplicate pending invitation is rejected for " + role);
                    Check(!Allowed(s => s.Respond(inviteId, true), outsider), "other user cannot accept invitation for " + role);
                    using (var db = open()) await db.Users.Where(item => item.Id == user.UserId)
                        .ExecuteUpdateAsync(update => update.SetProperty(item => item.EmailConfirmed, false));
                    Check(!Allowed(s => s.Respond(inviteId, true), user), "unconfirmed email cannot accept invitation for " + role);
                    using (var db = open())
                    {
                        Check(await db.ProjectInvitations.AnyAsync(item => item.Id == inviteId && item.Status == InvitationStatus.Pending) &&
                            !await db.ProjectMembers.AnyAsync(item => item.ProjectId == projectId && item.UserId == user.UserId),
                            "rejected unconfirmed acceptance preserves pending invitation and membership for " + role);
                        await db.Users.Where(item => item.Id == user.UserId)
                            .ExecuteUpdateAsync(update => update.SetProperty(item => item.EmailConfirmed, true));
                    }
                    Check(Allowed(s => s.Respond(inviteId, true), user), "recipient accepts invitation for " + role);
                    Check(!InviteAllowed(projectId, owner, user.Email, role), "accepted member cannot be invited again for " + role);
                    using (var db = open())
                    {
                        Check(new ProjectService(db, user).GetProject(projectId)?.Id == projectId && await db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == user.UserId && m.Role == role), "accepted membership grants private project access for " + role);
                        Check(new CollaborationService(db, owner).GetInvitations(projectId).Single(i => i.Id == inviteId).Status == InvitationStatus.Accepted, "accepted invitation history retained for " + role);
                    }
                }
                Check(!InviteAllowed(projectId, owner, "missing-" + Guid.NewGuid().ToString("N") + "@example.invalid", ProjectRole.Member), "unregistered recipient is rejected");
                Check(!InviteAllowed(projectId, owner, outsider.Email, ProjectRole.Owner), "Owner cannot be invited as a second owner");
                Check(!InviteAllowed(projectId, admin, outsider.Email, ProjectRole.Admin), "Admin cannot invite another Admin");
                foreach (var user in new[] { member, viewer, outsider })
                    Check(!InviteAllowed(projectId, user, outsider.Email, ProjectRole.Member), "non-manager cannot invite for " + Array.IndexOf(accounts, user));

                Guid rejectedId;
                using (var db = open()) rejectedId = new CollaborationService(db, admin).Invite(projectId, outsider.Email, ProjectRole.Member).Id;
                Check(Allowed(s => s.Respond(rejectedId, false), outsider), "recipient rejects invitation");
                using (var db = open())
                    Check(new CollaborationService(db, owner).GetInvitations(projectId).Single(i => i.Id == rejectedId).Status == InvitationStatus.Rejected && new ProjectService(db, outsider).GetProject(projectId) is null, "rejected history grants no access");
                Check(!Allowed(s => s.Respond(rejectedId, true), outsider), "rejected invitation cannot later be accepted");
                Guid cancelledId;
                using (var db = open()) cancelledId = new CollaborationService(db, owner).Invite(projectId, outsider.Email, ProjectRole.Viewer).Id;
                Check(!Allowed(s => s.Cancel(projectId, cancelledId), member), "Member cannot cancel invitations");
                Check(Allowed(s => s.Cancel(projectId, cancelledId), admin), "Admin cancels a Viewer invitation");
                Check(!Allowed(s => s.Respond(cancelledId, true), outsider), "cancelled invitation cannot be accepted");
                using (var db = open())
                    Check(new CollaborationService(db, owner).GetInvitations(projectId).Single(i => i.Id == cancelledId).Status == InvitationStatus.Cancelled, "cancelled invitation history retained");
                var duplicateInvites = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
                    InviteAllowed(projectId, owner, outsider.Email, ProjectRole.Member))));
                Check(duplicateInvites.Count(allowed => allowed) == 1, "four concurrent invitations yield exactly one pending invitation");
                using (var db = open())
                {
                    var pending = new CollaborationService(db, owner).GetInvitations(projectId)
                        .Single(i => i.InviteeId == outsider.UserId && i.Status == InvitationStatus.Pending);
                    Check(Allowed(s => s.Cancel(projectId, pending.Id), owner), "concurrent invitation fixture is cancelled");
                }
                using (var session = host.CreateSession())
                {
                    await host.SignIn(session, outsider);
                    var history = WebUtility.HtmlDecode(await session.Client.GetStringAsync("/Invitations"));
                    Check(history.Contains("Özel proje") && !history.Contains(marker),
                        "resolved rejected and cancelled history hides inaccessible project metadata");
                }

                foreach (var actor in new[] { owner, admin, member, viewer, outsider })
                {
                    Check(!Allowed(s => s.ChangeRole(projectId, owner.UserId, ProjectRole.Viewer), actor), "Owner role protected against actor " + Array.IndexOf(accounts, actor));
                    Check(!Allowed(s => s.RemoveMember(projectId, owner.UserId), actor), "Owner membership protected against actor " + Array.IndexOf(accounts, actor));
                }
                Check(!Allowed(s => s.ChangeRole(projectId, admin.UserId, ProjectRole.Viewer), admin), "Admin cannot change own administrator role");
                Check(!Allowed(s => s.ChangeRole(projectId, member.UserId, ProjectRole.Admin), admin), "Admin cannot promote Member to Admin");
                Check(!Allowed(s => s.ChangeRole(projectId, viewer.UserId, ProjectRole.Member), member), "Member cannot change roles");
                Check(Allowed(s => s.ChangeRole(projectId, viewer.UserId, ProjectRole.Member), admin), "Admin promotes Viewer to Member");
                Check(Allowed(s => s.ChangeRole(projectId, viewer.UserId, ProjectRole.Viewer), owner), "Owner restores Viewer role");

                TaskItem ownedTask;
                TaskItem memberTask;
                using (var db = open())
                {
                    ownedTask = new TaskItem(marker + " owner task", "Creator remains owner", Priority.Normal, Status.Todo) { DueDate = TaskDates.ToUtc(new DateOnly(2028, 5, 10)), AssigneeId = member.UserId };
                    new TaskService(db, owner).GorevEkle(ownedTask, projectId);
                    memberTask = new TaskItem(marker + " member task", "", Priority.High, Status.Todo);
                    new TaskService(db, member).GorevEkle(memberTask, projectId);
                    Check(ownedTask.OwnerId == owner.UserId && ownedTask.AssigneeId == member.UserId && memberTask.OwnerId == member.UserId && memberTask.AssigneeId is null, "creator and nullable single assignee remain distinct");
                }
                foreach (var actor in new[] { owner, admin, member, viewer })
                {
                    using var db = open();
                    var service = new TaskService(db, actor);
                    Check(service.GorevGetir(ownedTask.Id)?.Id == ownedTask.Id && service.TumGorevleriGetir(projectId: projectId).Count == 2, "shared task reads cover accepted role " + Array.IndexOf(accounts, actor));
                    Check(service.TakvimGorevleriniGetir(ownedTask.DueDate!.Value, ownedTask.DueDate.Value.AddDays(1), projectId: projectId).Any(t => t.Id == ownedTask.Id), "shared calendar reads cover accepted role " + Array.IndexOf(accounts, actor));
                }
                using (var db = open())
                {
                    var service = new TaskService(db, member);
                    Check(service.GorevGuncelle(ownedTask.Id, ownedTask.Title, ownedTask.Description, Priority.High, Status.InProgress, ownedTask.DueDate), "Member edits a task created by Owner");
                    service.GorevDurumunuGuncelle(ownedTask.Id, Status.Todo);
                    Check(service.GorevGetir(ownedTask.Id)?.Status == Status.Todo, "Member changes shared board status");
                    var disposable = new TaskItem(marker + " deletable", "", Priority.Normal, Status.Todo);
                    service.GorevEkle(disposable, projectId);
                    service.GorevSil(disposable.Id);
                    Check(!await db.Tasks.AnyAsync(t => t.Id == disposable.Id), "Member deletes a project task");
                }
                var deniedSnapshot = await Snapshot();
                foreach (var actor in new[] { viewer, outsider })
                {
                    using var db = open();
                    var service = new TaskService(db, actor);
                    bool created = false;
                    try { service.GorevEkle(new TaskItem(marker + " denied create", "", Priority.Normal, Status.Todo), projectId); created = true; }
                    catch (GecersizGorevException) { }
                    Check(!created, "task creation denied for read-only or unrelated actor " + Array.IndexOf(accounts, actor));
                    bool updated;
                    try { updated = service.GorevGuncelle(ownedTask.Id, "denied", "", Priority.Low, Status.Completed, null); }
                    catch (GecersizGorevException) { updated = false; }
                    Check(!updated && !Assign(ownedTask.Id, actor.UserId, actor), "edit and assignment denied for read-only or unrelated actor " + Array.IndexOf(accounts, actor));
                }
                Check(await Snapshot() == deniedSnapshot, "rejected role writes preserve all project and task fields");
                Check(!Assign(ownedTask.Id, outsider.UserId, owner), "assignment to nonmember is rejected");
                Check(Assign(ownedTask.Id, member.UserId, member), "Member can assign a task to self");
                Check(Assign(ownedTask.Id, null, member), "Member can clear assignment");
                Check(Assign(ownedTask.Id, admin.UserId, owner), "Owner can assign another accepted member");
                Check(Assign(ownedTask.Id, member.UserId, admin), "Admin can reassign task to Member");
                Guid crossTaskId;
                using (var db = open())
                {
                    var otherProject = new ProjectService(db, admin).Create(marker + " other project", "", "X" + Guid.NewGuid().ToString("N")[..10], "#228855", "book");
                    var invitation = new CollaborationService(db, admin).Invite(otherProject.Id, member.Email, ProjectRole.Member);
                    Check(Allowed(s => s.Respond(invitation.Id, true), member), "Member accepts a second private project");
                    var crossTask = new TaskItem(marker + " cross-project responsibility", "", Priority.Normal, Status.Todo) { AssigneeId = member.UserId };
                    new TaskService(db, admin).GorevEkle(crossTask, otherProject.Id);
                    crossTaskId = crossTask.Id;
                }
                using (var db = open())
                {
                    var service = new TaskService(db, member);
                    Check(service.TumGorevleriGetir(marker, scope: "assigned").Select(t => t.Id).OrderBy(id => id)
                        .SequenceEqual(new[] { ownedTask.Id, crossTaskId }.OrderBy(id => id)), "assigned scope combines accessible responsibilities across projects");
                    Check(service.TumGorevleriGetir(marker, assigneeId: member.UserId, projectId: projectId).Single().Id == ownedTask.Id,
                        "assignee filter respects selected project");
                    Check(service.TumGorevleriGetir(marker, assigneeId: "unassigned", projectId: projectId).Single().Id == memberTask.Id,
                        "unassigned filter excludes assigned project tasks");
                    Check(service.TumGorevleriGetir(marker, scope: "created").Single().Id == memberTask.Id,
                        "created scope uses original task creator across shared projects");
                    foreach (var scope in new[] { "assigned", "created", "all" })
                    {
                        var scopedTasks = service.TumGorevleriGetir(scope: scope);
                        var summary = service.OzetGetir(scope: scope);
                        Check(summary.Total == scopedTasks.Count && summary.Todo == scopedTasks.Count(t => t.Status == Status.Todo)
                            && summary.InProgress == scopedTasks.Count(t => t.Status == Status.InProgress)
                            && summary.Completed == scopedTasks.Count(t => t.Status == Status.Completed),
                            "MyTasks summary matches every status in " + scope + " scope");
                    }
                }
                using (var db = open())
                {
                    var creator = await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == ownedTask.Id);
                    Check(creator.OwnerId == owner.UserId && creator.Code == ownedTask.Code && creator.CreatedDate.Ticks / 10 == ownedTask.CreatedDate.Ticks / 10, "assignment preserves task creator, permanent code and creation date");
                }

                await HttpChecks(host, open, accounts, projectId, ownedTask, memberTask, marker, Check);
                if (Environment.GetEnvironmentVariable("WORKFLOW_BROWSER_CHECKS") == "1")
                {
                    using var browserSession = host.CreateSession();
                    await host.SignIn(browserSession, owner);
                    var start = new ProcessStartInfo("powershell")
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                        Path.Combine(Directory.GetCurrentDirectory(), "Tests", "CollaborationBrowserChecks.ps1"),
                        "-BaseUrl", host.BaseUri.ToString().TrimEnd('/'), "-ProjectId", projectId.ToString(),
                        "-TaskId", ownedTask.Id.ToString(), "-CurrentUserId", owner.UserId })
                        start.ArgumentList.Add(argument);
                    host.ConfigureBrowser(start, browserSession);
                    foreach (var (actor, role) in new[] { (admin, "ADMIN"), (member, "MEMBER"), (viewer, "VIEWER") })
                    {
                        using var roleSession = host.CreateSession();
                        await host.SignIn(roleSession, actor);
                        start.Environment["WORKFLOW_BROWSER_" + role + "_COOKIE"] =
                            roleSession.Cookies.GetCookies(host.BaseUri)[".WorkFlow.Identity"]!.Value;
                    }
                    using var browser = Process.Start(start)!;
                    var output = browser.StandardOutput.ReadToEndAsync();
                    var errors = browser.StandardError.ReadToEndAsync();
                    await browser.WaitForExitAsync();
                    var stdout = await output;
                    Console.Write(stdout);
                    if (browser.ExitCode != 0)
                        throw new InvalidOperationException("Collaboration browser checks failed: " + await errors);
                    count += Regex.Matches(stdout, "(?m)^PASS:").Count;
                }

                var beforeRemoval = await Snapshot();
                Check(!Allowed(s => s.RemoveMember(projectId, admin.UserId), admin), "Admin cannot remove administrator membership");
                Check(!Allowed(s => s.RemoveMember(projectId, member.UserId), viewer), "Viewer cannot remove members");
                Check(await Snapshot() == beforeRemoval, "denied removals preserve assignments and memberships");
                var removalRace = await Task.WhenAll(
                    Task.Run(() => Allowed(s => s.RemoveMember(projectId, member.UserId), admin)),
                    Task.Run(() => Assign(ownedTask.Id, member.UserId, owner)));
                Check(removalRace[0], "Admin removes Member while assignment runs concurrently");
                using (var db = open())
                {
                    var saved = await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == ownedTask.Id);
                    Check(saved.AssigneeId is null && saved.OwnerId == owner.UserId && saved.Code == ownedTask.Code, "removal clears responsibility and preserves owner task and code");
                    Check(await db.Tasks.AnyAsync(t => t.Id == memberTask.Id && t.OwnerId == member.UserId), "removal preserves tasks created by removed member");
                    Check(await db.Tasks.AnyAsync(t => t.Id == crossTaskId && t.AssigneeId == member.UserId), "removal preserves responsibility in another accepted project");
                    Check(new ProjectService(db, member).GetProject(projectId) is null && new TaskService(db, member).GorevGetir(memberTask.Id) is null, "removed member loses access to own former shared tasks");
                    var acceptedHistory = new CollaborationService(db, member).GetMyInvitations()
                        .Single(invitation => invitation.ProjectId == projectId && invitation.Status == InvitationStatus.Accepted);
                    Check(!acceptedHistory.CanViewProject && acceptedHistory.Project.Name == "Özel proje" && string.IsNullOrEmpty(acceptedHistory.Project.Code),
                        "removed member keeps accepted invitation history with private project metadata redacted");
                }
                using (var session = host.CreateSession())
                {
                    await host.SignIn(session, owner);
                    using var formerAvatar = await session.Client.GetAsync($"/Collaboration/Avatar?projectId={projectId}&userId={member.UserId}");
                    Check(formerAvatar.StatusCode == HttpStatusCode.NotFound, "remaining Owner cannot load former member avatar through removed project membership");
                }
                using (var session = host.CreateSession())
                {
                    await host.SignIn(session, member);
                    using var formerMembers = await session.Client.GetAsync("/Collaboration/Members?projectId=" + projectId);
                    using var formerAvatar = await session.Client.GetAsync($"/Collaboration/Avatar?projectId={projectId}&userId={member.UserId}");
                    Check(formerMembers.StatusCode == HttpStatusCode.NotFound && formerAvatar.StatusCode == HttpStatusCode.NotFound,
                        "removed actor cannot use former project search or avatar endpoints");
                }
                Check(!Assign(ownedTask.Id, member.UserId, owner), "removed member cannot be assigned again");
                using (var db = open())
                    Check(new ProjectService(db, owner).SetArchived(projectId, true), "Owner archives collaboration project");
                Check(!Assign(ownedTask.Id, admin.UserId, owner), "archived project rejects assignment");
                using (var db = open())
                    Check(new TaskService(db, viewer).GorevGetir(ownedTask.Id)?.Id == ownedTask.Id, "accepted Viewer retains archived historical read access");
            }
            finally
            {
                using var cleanup = open();
                var fixtureUsers = accounts.Select(account => account.UserId).ToArray();
                await cleanup.Tasks.Where(t => t.OwnerId != null && fixtureUsers.Contains(t.OwnerId) && t.Title.StartsWith(marker)).ExecuteDeleteAsync();
            }
        }
        Check(await Snapshot() == baseline, "original tasks, projects, members and invitation history preserved after fixture cleanup");
        return count;
    }

    private static async Task HttpChecks(TestAuthHost host, Func<WorkFlowDbContext> open, TestAccount[] accounts,
        Guid projectId, TaskItem task, TaskItem memberTask, string marker, Action<bool, string> check)
    {
        foreach (var (actor, index) in accounts.Select((account, index) => (account, index)))
        {
            using var session = host.CreateSession();
            await host.SignIn(session, actor);
            var client = session.Client;
            var token = TestAuthHost.Token(await client.GetStringAsync("/Tasks/MyTasks?scope=all"));
            using (var response = await client.GetAsync("/Collaboration/Members?projectId=" + projectId))
            {
                check(response.StatusCode == (index == 4 ? HttpStatusCode.NotFound : HttpStatusCode.OK), "member directory respects private project access for role " + index);
                if (index != 4)
                {
                    using var members = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var ids = members.RootElement.EnumerateArray().Select(item => item.GetProperty("userId").GetString()).Order().ToArray();
                    check(ids.SequenceEqual(accounts.Take(4).Select(account => account.UserId).Order()), "member picker exposes accepted membership only for role " + index);
                }
            }
            using (var avatar = await client.GetAsync($"/Collaboration/Avatar?projectId={projectId}&userId={accounts[2].UserId}"))
            {
                check(avatar.StatusCode == (index == 4 ? HttpStatusCode.NotFound : HttpStatusCode.OK), "avatar requires private project access for role " + index);
                if (index != 4)
                {
                    var jpeg = await avatar.Content.ReadAsByteArrayAsync();
                    check(avatar.Content.Headers.ContentType?.MediaType == "image/jpeg" && jpeg is [255, 216, ..],
                        "shared member avatar serves actual JPEG content for role " + index);
                    check(avatar.Headers.CacheControl?.NoStore == true,
                        "shared member avatar forbids caching for role " + index);
                    check(avatar.Headers.TryGetValues("X-Content-Type-Options", out var policies) && policies.Contains("nosniff"),
                        "shared member avatar forbids MIME sniffing for role " + index);
                }
            }
            if (index != 4)
            {
                using var matches = await client.GetAsync("/Collaboration/Members?projectId=" + projectId + "&search=" + Uri.EscapeDataString("Shared Test Member"));
                using var matchedUsers = JsonDocument.Parse(await matches.Content.ReadAsStringAsync());
                check(matchedUsers.RootElement.EnumerateArray().Single().GetProperty("userId").GetString() == accounts[2].UserId,
                    "member search selects only matching accepted member for role " + index);
            }
            foreach (var path in new[] { "/Tasks?projectId=", "/Tasks?view=board&projectId=", "/Calendar?projectId=", "/Projects/Details/" })
            {
                using var response = await client.GetAsync(path + projectId);
                check(response.StatusCode == (index == 4 ? HttpStatusCode.NotFound : HttpStatusCode.OK), "private shared HTTP route enforced for role " + index + " at " + path);
            }
            foreach (var scope in new[] { "assigned", "created", "all" })
            {
                var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Tasks/MyTasks?scope=" + scope));
                bool visible = index != 4 && (scope == "all" || scope == "assigned" && index == 2 || scope == "created" && index == 0);
                check(html.Contains(task.Title) == visible, "MyTasks " + scope + " includes only permitted responsibility or creator scope for role " + index);
                if (scope == "created") check(html.Contains(memberTask.Title) == (index == 2), "created scope keeps creator separate for role " + index);
            }
            foreach (var (path, fields) in new[]
            {
                ("/Tasks/Assign", new Dictionary<string,string> { ["id"] = task.Id.ToString(), ["assigneeId"] = actor.UserId, ["projectId"] = projectId.ToString() }),
                ("/Projects/Invite", new Dictionary<string,string> { ["id"] = projectId.ToString(), ["email"] = accounts[4].Email, ["role"] = "Member" }),
                ("/Projects/ChangeRole", new Dictionary<string,string> { ["id"] = projectId.ToString(), ["userId"] = accounts[2].UserId, ["role"] = "Viewer" }),
                ("/Projects/RemoveMember", new Dictionary<string,string> { ["id"] = projectId.ToString(), ["userId"] = accounts[2].UserId }),
                ("/Projects/CancelInvitation", new Dictionary<string,string> { ["id"] = projectId.ToString(), ["invitationId"] = Guid.NewGuid().ToString() }),
                ("/Invitations/Accept", new Dictionary<string,string> { ["id"] = Guid.NewGuid().ToString() }),
                ("/Invitations/Reject", new Dictionary<string,string> { ["id"] = Guid.NewGuid().ToString() })
            })
            {
                using var response = await client.PostAsync(path, new FormUrlEncodedContent(fields));
                check(response.StatusCode == HttpStatusCode.BadRequest, "CSRF protects collaboration mutation for role " + index + " at " + path);
            }
            if (index is 3 or 4)
            {
                foreach (var (path, fields) in new[]
                {
                    ("/Tasks/Assign", new Dictionary<string,string> { ["id"] = task.Id.ToString(), ["assigneeId"] = accounts[2].UserId }),
                    ("/Tasks/Delete", new Dictionary<string,string> { ["gorevId"] = task.Id.ToString() }),
                    ("/Tasks/UpdateStatus", new Dictionary<string,string> { ["gorevId"] = task.Id.ToString(), ["yeniDurum"] = "2" }),
                    ("/Tasks/UpdateBoardStatus", new Dictionary<string,string> { ["gorevId"] = task.Id.ToString(), ["yeniDurum"] = "2" }),
                    ("/Projects/RemoveMember", new Dictionary<string,string> { ["id"] = projectId.ToString(), ["userId"] = accounts[0].UserId })
                })
                {
                    fields["__RequestVerificationToken"] = token;
                    using var response = await client.PostAsync(path, new FormUrlEncodedContent(fields));
                    check(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, "backend denies forged privileged HTTP mutation for role " + index + " at " + path);
                }
            }
        }
        using var read = open();
        check(await read.Tasks.AsNoTracking().AnyAsync(t => t.Id == task.Id && t.AssigneeId == accounts[2].UserId && t.Status == Status.Todo && t.Title.StartsWith(marker)), "rejected HTTPS writes preserve assigned shared task");
        using (var anonymous = host.CreateSession())
        {
            using var directory = await anonymous.Client.GetAsync("/Collaboration/Members?projectId=" + projectId);
            using var avatar = await anonymous.Client.GetAsync($"/Collaboration/Avatar?projectId={projectId}&userId={accounts[2].UserId}");
            check(directory.StatusCode == HttpStatusCode.Redirect && avatar.StatusCode == HttpStatusCode.Redirect,
                "anonymous member directory and avatar requests require sign-in");
        }
        using var ownerSession = host.CreateSession();
        using var recipientSession = host.CreateSession();
        await host.SignIn(ownerSession, accounts[0]);
        await host.SignIn(recipientSession, accounts[4]);
        var ownerToken = TestAuthHost.Token(await ownerSession.Client.GetStringAsync("/Tasks/MyTasks?scope=all"));
        var recipientToken = TestAuthHost.Token(await recipientSession.Client.GetStringAsync("/Invitations"));
        async Task<HttpStatusCode> Post(TestSession session, string path, Dictionary<string, string> fields)
        {
            fields["__RequestVerificationToken"] = session == ownerSession ? ownerToken : recipientToken;
            using var response = await session.Client.PostAsync(path, new FormUrlEncodedContent(fields));
            return response.StatusCode;
        }
        Dictionary<string, string> InvitationFields() => new()
        {
            ["id"] = projectId.ToString(), ["email"] = accounts[4].Email, ["role"] = "Member"
        };
        Guid PendingId()
        {
            using var db = open();
            return new CollaborationService(db, accounts[4]).GetMyInvitations()
                .Single(invitation => invitation.ProjectId == projectId && invitation.Status == InvitationStatus.Pending).Id;
        }
        check(await Post(ownerSession, "/Projects/Invite", InvitationFields()) == HttpStatusCode.Redirect, "normal authenticated form sends in-app invitation");
        var firstId = PendingId();
        var inbox = WebUtility.HtmlDecode(await recipientSession.Client.GetStringAsync("/Invitations"));
        check(inbox.Contains(marker) && inbox.Contains("/Invitations/Accept") && inbox.Contains("/Invitations/Reject"), "recipient inbox renders actionable private invitation");
        check(await Post(recipientSession, "/Invitations/Reject", new() { ["id"] = firstId.ToString() }) == HttpStatusCode.Redirect, "normal recipient form rejects invitation");
        using (var db = open())
            check(!await db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == accounts[4].UserId), "HTTP rejection creates no membership");
        check(await Post(ownerSession, "/Projects/Invite", InvitationFields()) == HttpStatusCode.Redirect, "normal form permits fresh invitation after rejection");
        var cancelledId = PendingId();
        check(await Post(ownerSession, "/Projects/CancelInvitation", new() { ["id"] = projectId.ToString(), ["invitationId"] = cancelledId.ToString() }) == HttpStatusCode.Redirect, "normal manager form cancels invitation");
        check(await Post(recipientSession, "/Invitations/Accept", new() { ["id"] = cancelledId.ToString() }) == HttpStatusCode.NotFound, "HTTP cannot accept cancelled invitation");
        check(await Post(ownerSession, "/Projects/Invite", InvitationFields()) == HttpStatusCode.Redirect, "normal form permits fresh invitation after cancellation");
        var acceptedId = PendingId();
        check(await Post(recipientSession, "/Invitations/Accept", new() { ["id"] = acceptedId.ToString() }) == HttpStatusCode.Redirect, "normal recipient form accepts invitation");
        check(await Post(recipientSession, "/Invitations/Accept", new() { ["id"] = acceptedId.ToString() }) == HttpStatusCode.NotFound, "HTTP duplicate acceptance cannot repeat membership change");
        using (var sharedResponse = await recipientSession.Client.GetAsync("/Tasks?view=board&projectId=" + projectId))
            check(sharedResponse.StatusCode == HttpStatusCode.OK && (await sharedResponse.Content.ReadAsStringAsync()).Contains(task.Code), "HTTP acceptance opens shared project Kanban");
        check(await Post(recipientSession, "/Tasks/Assign", new() { ["id"] = task.Id.ToString(), ["assigneeId"] = accounts[4].UserId }) == HttpStatusCode.Redirect, "normal task form assigns responsibility to self");
        using (var db = open())
            check(await db.Tasks.AnyAsync(t => t.Id == task.Id && t.AssigneeId == accounts[4].UserId && t.OwnerId == accounts[0].UserId), "HTTP assignment persists assignee independently from creator");
        check(await Post(ownerSession, "/Projects/RemoveMember", new() { ["id"] = projectId.ToString(), ["userId"] = accounts[4].UserId }) == HttpStatusCode.Redirect, "normal manager form removes accepted member");
        using (var db = open())
            check(await db.Tasks.AnyAsync(t => t.Id == task.Id && t.AssigneeId == null && t.OwnerId == accounts[0].UserId), "HTTP removal clears assignment while retaining task");
        using (var inaccessible = await recipientSession.Client.GetAsync("/Tasks/Details/" + task.Id))
            check(inaccessible.StatusCode == HttpStatusCode.NotFound, "HTTP removed member loses shared task access");
        check(await Post(ownerSession, "/Tasks/Assign", new() { ["id"] = task.Id.ToString(), ["assigneeId"] = accounts[2].UserId }) == HttpStatusCode.Redirect, "normal task form assigns another accepted project member");
    }
}
