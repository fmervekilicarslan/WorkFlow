using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

internal static class TeamNotificationChecks
{
    public static async Task RunFocused()
    {
        var connection = await TestDatabase.VerifiedConnection();
        WorkFlowDbContext Open() => new(new DbContextOptionsBuilder<WorkFlowDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
        using (var db = Open())
            if ((await db.Database.GetPendingMigrationsAsync()).Any())
                throw new InvalidOperationException("Team notification checks require the existing migrated isolated schema.");
        await using var host = await TestAuthHost.Start(connection.ConnectionString);
        Console.WriteLine($"{await Run(host, Open)} team notification checks passed.");
    }

    public static async Task<int> Run(TestAuthHost host, Func<WorkFlowDbContext> open)
    {
        var count = 0;
        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException("Team notifications " + label);
            count++;
            Console.WriteLine("PASS: Team notifications " + label);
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
                'tokens',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "UserId","LoginProvider","Name") FROM "AspNetUserTokens" x),
                'invites',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "ProjectInvitations" x),
                'comments',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskComments" x),
                'activities',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskActivities" x),
                'followers',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "TaskId","UserId") FROM "TaskFollowers" x),
                'notifications',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "Id") FROM "TaskNotifications" x),
                'migrations',(SELECT jsonb_agg(to_jsonb(x) ORDER BY "MigrationId") FROM "__EFMigrationsHistory" x),
                'sequence',(SELECT last_value::text||':'||is_called::text FROM "TaskCodeSequence")
            )::text) AS "Value"
            """;
        var baseline = Read(db => db.Database.SqlQueryRaw<string>(BaselineSql).Single());
        await using (var creator = await TestAccount.Create(open))
        await using (var assignee = await TestAccount.Create(open))
        await using (var follower = await TestAccount.Create(open))
        await using (var commenter = await TestAccount.Create(open))
        await using (var viewer = await TestAccount.Create(open))
        await using (var outsider = await TestAccount.Create(open))
        await using (var invitee = await TestAccount.Create(open))
        {
            var accounts = new[] { creator, assignee, follower, commenter, viewer, outsider, invitee };
            var marker = "NT" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            Guid projectId;
            using (var db = open())
            {
                projectId = new ProjectService(db, creator).Create(marker, "Notification fixture", marker, "#7864D9", "folder").Id;
                foreach (var account in new[] { assignee, follower, commenter, viewer })
                    db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = account.UserId,
                        Role = account == viewer ? ProjectRole.Viewer : ProjectRole.Member });
                foreach (var (account, index) in accounts.Select((account, index) => (account, index)))
                    db.Users.Single(user => user.Id == account.UserId).DisplayName = "Notify User " + index;
                db.SaveChanges();
            }
            var sessions = new Dictionary<string, TestSession>();
            var tokens = new Dictionary<string, string>();
            try
            {
                foreach (var account in accounts)
                {
                    var session = host.CreateSession();
                    sessions.Add(account.UserId, session);
                    await host.SignIn(session, account);
                    tokens[account.UserId] = TestAuthHost.Token(await session.Client.GetStringAsync("/Notifications"));
                }
                Task<string> Inbox(TestAccount account) => sessions[account.UserId].Client.GetStringAsync("/Notifications");
                async Task<HttpStatusCode> Post(TestAccount account, string action, bool csrf = true, params (string Key, string Value)[] fields)
                {
                    var values = fields.Select(field => new KeyValuePair<string, string>(field.Key, field.Value)).ToList();
                    if (csrf) values.Add(new("__RequestVerificationToken", tokens[account.UserId]));
                    using var request = new HttpRequestMessage(HttpMethod.Post, action);
                    if (action.StartsWith("/TaskWorkspace/", StringComparison.Ordinal)) request.Headers.Accept.ParseAdd("application/json");
                    request.Content = new FormUrlEncodedContent(values);
                    using var response = await sessions[account.UserId].Client.SendAsync(request);
                    return response.StatusCode;
                }
                Task<HttpStatusCode> Mark(TestAccount account, Guid id, string source = "task", bool csrf = true) =>
                    Post(account, "/Notifications/MarkRead", csrf, ("id", id.ToString()), ("source", source));
                void Badges(string html, int expected, string label)
                {
                    var badges = Regex.Matches(html, "data-unread-notification-count=\"(\\d+)\"")
                        .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    Check(expected == 0 ? badges.All(value => value == 0) : badges.Length >= 2 && badges.All(value => value == expected), label);
                }
                string TokenSnapshot(TestAccount account) => Read(db => JsonSerializer.Serialize(db.UserTokens.AsNoTracking()
                    .Where(token => token.UserId == account.UserId).OrderBy(token => token.LoginProvider).ThenBy(token => token.Name)
                    .Select(token => new { token.LoginProvider, token.Name, token.Value }).ToArray()));

                Guid invitationId;
                using (var db = open()) invitationId = new CollaborationService(db, creator).Invite(projectId, invitee.Email, ProjectRole.Member).Id;
                var inviteInbox = await Inbox(invitee);
                Check(Rows(inviteInbox).Count(row => row.Id == invitationId && row.Source == "invitation") == 1,
                    "pending invitation appears exactly once for its recipient");
                Badges(inviteInbox, 1, "desktop and mobile badges include recipient pending invitation");
                foreach (var account in accounts.Where(account => account != invitee))
                    Check(Rows(await Inbox(account)).All(row => row.Id != invitationId), "invitation is hidden from unrelated inbox " + Array.IndexOf(accounts, account));
                var duplicateDenied = false;
                using (var db = open())
                {
                    try { new CollaborationService(db, creator).Invite(projectId, invitee.Email.ToUpperInvariant(), ProjectRole.Member); }
                    catch (GecersizGorevException) { duplicateDenied = true; }
                }
                Check(duplicateDenied && Read(db => db.ProjectInvitations.Count(item => item.ProjectId == projectId && item.Status == InvitationStatus.Pending)) == 1,
                    "duplicate pending invitation creates no extra invitation or notification");
                Check(await Mark(creator, invitationId, "invitation") == HttpStatusCode.NotFound,
                    "inviter cannot mark recipient invitation as read");
                Check(await Mark(invitee, invitationId, "invitation", false) == HttpStatusCode.BadRequest,
                    "invitation read action requires CSRF");
                Check(await Mark(invitee, invitationId, "invitation") == HttpStatusCode.Redirect,
                    "recipient marks invitation as read through normal HTTPS form");
                var readTokens = TokenSnapshot(invitee);
                Check(readTokens != "[]", "invitation read state is persisted for the recipient");
                Badges(await Inbox(invitee), 0, "recipient badge drops after marking invitation read");
                Check(await Mark(invitee, invitationId, "invitation") == HttpStatusCode.Redirect && TokenSnapshot(invitee) == readTokens,
                    "repeated invitation mark-read keeps one persistent read state");
                using (var fresh = host.CreateSession())
                {
                    await host.SignIn(fresh, invitee);
                    var freshInbox = await fresh.Client.GetStringAsync("/Notifications");
                    Check(Rows(freshInbox).Single(row => row.Id == invitationId && row.Source == "invitation").IsRead,
                        "invitation read status survives a fresh authenticated session");
                }
                Check(await Post(invitee, "/Invitations/Reject", true, ("id", invitationId.ToString())) == HttpStatusCode.Redirect,
                    "recipient rejects invitation through normal form");
                await CheckResponse(invitationId, "rejection");
                Guid acceptedId;
                using (var db = open()) acceptedId = new CollaborationService(db, creator).Invite(projectId, invitee.Email, ProjectRole.Member).Id;
                Check(Rows(await Inbox(invitee)).Count(row => row.Id == acceptedId && row.Source == "invitation") == 1,
                    "fresh invitation receives an independent inbox row after rejection");
                Check(await Post(invitee, "/Invitations/Accept", true, ("id", acceptedId.ToString())) == HttpStatusCode.Redirect,
                    "recipient accepts fresh invitation through normal form");
                await CheckResponse(acceptedId, "acceptance");
                Check(await Post(invitee, "/Invitations/Accept", true, ("id", acceptedId.ToString())) == HttpStatusCode.NotFound,
                    "repeated acceptance cannot generate another invitation response");
                using (var db = open()) new CollaborationService(db, creator).RemoveMember(projectId, invitee.UserId);
                var removedInviteeInbox = WebUtility.HtmlDecode(await Inbox(invitee));
                Check(!removedInviteeInbox.Contains(marker), "removed invitee history hides private project metadata");

                async Task CheckResponse(Guid id, string label)
                {
                    var responses = Rows(await Inbox(creator)).Where(row => row.Id == id && row.Source == "invitation-response").ToArray();
                    Check(responses.Length <= 1, label + " creates at most one inviter response notification");
                    foreach (var account in accounts.Where(account => account != creator))
                        Check(Rows(await Inbox(account)).All(row => row.Id != id || row.Source != "invitation-response"),
                            label + " response is limited to inviter for account " + Array.IndexOf(accounts, account));
                    if (responses.Length == 0) return;
                    Check(await Mark(invitee, id, "invitation-response") == HttpStatusCode.NotFound,
                        label + " recipient cannot mark inviter response as read");
                    Check(await Mark(creator, id, "invitation-response") == HttpStatusCode.Redirect,
                        label + " inviter marks own response read");
                    Check(Rows(await Inbox(creator)).Single(row => row.Id == id && row.Source == "invitation-response").IsRead,
                        label + " response read status persists independently");
                }

                var task = new TaskItem(marker + " shared task", "Notification fixture", Priority.Normal, Status.Todo) { AssigneeId = assignee.UserId };
                using (var db = open()) new TaskService(db, creator).GorevEkle(task, projectId);
                List<TaskNotification> Notes() => Read(db => db.TaskNotifications.AsNoTracking().Where(note => note.TaskId == task.Id).OrderBy(note => note.Id).ToList());
                HashSet<Guid> NoteIds() => Notes().Select(note => note.Id).ToHashSet();
                List<TaskNotification> Delta(HashSet<Guid> before) => Notes().Where(note => !before.Contains(note.Id)).ToList();
                var assignment = Notes().Single();
                Check(assignment.UserId == assignee.UserId && assignment.ActorId == creator.UserId && assignment.Kind.ToString() == "Assignment",
                    "task creation produces one notification for its assignee excluding creator");
                Check(Rows(await Inbox(assignee)).Any(row => row.Id == assignment.Id && row.Source == "task"),
                    "assigned task appears in assignee notification inbox");
                Badges(await Inbox(assignee), 1, "desktop and mobile badges include own unread task assignment");
                Guid secondaryInvitation;
                using (var db = open())
                {
                    var secondaryProject = new ProjectService(db, creator).Create(marker + " secondary", "", marker + "B", "#228855", "book");
                    secondaryInvitation = new CollaborationService(db, creator).Invite(secondaryProject.Id, assignee.Email, ProjectRole.Member).Id;
                }
                var combined = await Inbox(assignee);
                Check(Rows(combined).Any(row => row.Id == secondaryInvitation && row.Source == "invitation")
                    && Rows(combined).Any(row => row.Id == assignment.Id && row.Source == "task"),
                    "unified inbox displays own task and project invitation together");
                Badges(combined, 2, "desktop and mobile badges sum unread invitation and task sources");
                Check(await Mark(assignee, secondaryInvitation, "invitation") == HttpStatusCode.Redirect,
                    "invitation can be read independently of unread task notification");
                Check(Notes().Single(note => note.Id == assignment.Id).ReadAtUtc is null,
                    "marking invitation does not mark task notification read");
                Badges(await Inbox(assignee), 1, "combined badge preserves remaining unread task source");
                var readBefore = Notes().Select(note => (note.Id, note.ReadAtUtc)).ToArray();
                Check(await Mark(follower, assignment.Id) == HttpStatusCode.NotFound && Notes().Select(note => (note.Id, note.ReadAtUtc)).SequenceEqual(readBefore),
                    "other accepted member cannot mark another user's task notification read");
                Check(await Mark(assignee, assignment.Id, "invitation") == HttpStatusCode.NotFound,
                    "task notification cannot be marked using invitation source");
                Check(await Mark(assignee, assignment.Id, "task", false) == HttpStatusCode.BadRequest,
                    "task notification read action requires CSRF");
                Check(await Mark(assignee, assignment.Id) == HttpStatusCode.Redirect,
                    "task recipient marks own assignment read");
                var readAt = Notes().Single(note => note.Id == assignment.Id).ReadAtUtc;
                Check(readAt.HasValue && await Mark(assignee, assignment.Id) == HttpStatusCode.Redirect
                    && Notes().Single(note => note.Id == assignment.Id).ReadAtUtc == readAt, "task mark-read is idempotent");
                Badges(await Inbox(assignee), 0, "task unread badge drops after mark-read");

                var beforeFollow = NoteIds();
                foreach (var account in new[] { follower, commenter })
                    using (var db = open()) new TaskWorkspaceService(db, account).SetFollowing(task.Id, true);
                using (var db = open()) new TaskWorkspaceService(db, follower).SetFollowing(task.Id, true);
                Check(NoteIds().SetEquals(beforeFollow), "following and repeated follow emit no self or duplicate task notifications");
                var beforeComment = NoteIds();
                Check(await Post(commenter, "/TaskWorkspace/AddComment", true, ("id", task.Id.ToString()), ("body", "Normal team comment")) == HttpStatusCode.OK,
                    "normal HTTPS comment succeeds");
                var commentNotes = Delta(beforeComment);
                Check(commentNotes.Count == 3 && commentNotes.Select(note => note.UserId).Order().SequenceEqual(new[] { creator.UserId, assignee.UserId, follower.UserId }.Order()),
                    "comment notifies creator and assignee without following plus eligible follower");
                Check(commentNotes.All(note => note.ActorId == commenter.UserId && note.Kind.ToString() == "Comment"),
                    "comment notifications carry distinct Comment kind and acting user");
                Check(commentNotes.All(note => note.UserId != commenter.UserId && note.UserId != viewer.UserId && note.UserId != outsider.UserId),
                    "comment excludes actor, unrelated Viewer and outsider");
                foreach (var account in new[] { creator, assignee, follower })
                    Check(Rows(await Inbox(account)).Any(row => commentNotes.Any(note => note.Id == row.Id && note.UserId == account.UserId)),
                        "comment appears only in intended recipient inbox " + Array.IndexOf(accounts, account));
                foreach (var account in new[] { creator, assignee })
                    using (var db = open()) new TaskWorkspaceService(db, account).SetFollowing(task.Id, true);
                var beforeMention = NoteIds();
                var mentioned = new[] { creator, assignee, follower, commenter, viewer, outsider };
                var body = string.Join(" ", mentioned.Select(account => "@Notify User " + Array.IndexOf(accounts, account)));
                var fields = new List<(string Key, string Value)> { ("id", task.Id.ToString()), ("body", body) };
                fields.AddRange(mentioned.Append(assignee).Select(account => ("mentionIds", account.UserId)));
                Check(await Post(commenter, "/TaskWorkspace/AddComment", true, fields.ToArray()) == HttpStatusCode.OK,
                    "HTTPS comment accepts duplicated mention input safely");
                var mentionNotes = Delta(beforeMention);
                Check(mentionNotes.Count == 4 && mentionNotes.Select(note => note.UserId).Order()
                    .SequenceEqual(new[] { creator.UserId, assignee.UserId, follower.UserId, viewer.UserId }.Order()),
                    "mentions deduplicate overlapping creator assignee follower recipients and exclude self and outsider");
                Check(mentionNotes.All(note => note.Kind.ToString() == "Mention"), "Mention takes precedence over general comment notification");
                Check(mentionNotes.GroupBy(note => note.UserId).All(group => group.Count() == 1), "one event creates one notification per recipient");
                var beforeDenied = NoteIds();
                Check(await Post(viewer, "/TaskWorkspace/AddComment", true, ("id", task.Id.ToString()), ("body", "Denied")) == HttpStatusCode.Forbidden,
                    "Viewer comment attempt is denied");
                Check(await Post(outsider, "/TaskWorkspace/AddComment", true, ("id", task.Id.ToString()), ("body", "Denied")) == HttpStatusCode.NotFound,
                    "outsider comment attempt is denied");
                Check(NoteIds().SetEquals(beforeDenied), "denied comments create no notifications");
                var latestComment = Read(db => db.TaskComments.AsNoTracking().Where(item => item.TaskId == task.Id).OrderByDescending(item => item.CreatedAtUtc).First());
                var noOpFields = new List<(string Key, string Value)>
                {
                    ("id", task.Id.ToString()), ("commentId", latestComment.Id.ToString()),
                    ("version", latestComment.Version.ToString()), ("body", latestComment.Body)
                };
                noOpFields.AddRange(latestComment.MentionIds.Select(id => ("mentionIds", id)));
                Check(await Post(commenter, "/TaskWorkspace/EditComment", true, noOpFields.ToArray()) == HttpStatusCode.OK && NoteIds().SetEquals(beforeDenied),
                    "no-op comment edit creates no duplicate mention notifications");
                var beforeAssign = NoteIds();
                using (var db = open()) new TaskService(db, creator).Assign(task.Id, follower.UserId);
                var reassignmentNotes = Delta(beforeAssign);
                Check(reassignmentNotes.Count(note => note.UserId == follower.UserId && note.Kind.ToString() == "Assignment") == 1,
                    "reassignment notifies new assignee once even when already following");
                Check(reassignmentNotes.All(note => note.UserId != creator.UserId && note.UserId != outsider.UserId),
                    "reassignment excludes actor and outsider");
                var noOpAssignment = NoteIds();
                using (var db = open()) new TaskService(db, creator).Assign(task.Id, follower.UserId);
                Check(NoteIds().SetEquals(noOpAssignment), "unchanged assignment emits no extra notifications");
                var beforeUpdate = NoteIds();
                using (var db = open()) new TaskService(db, creator).GorevDurumunuGuncelle(task.Id, Status.InProgress);
                var updateNotes = Delta(beforeUpdate);
                Check(updateNotes.Count == 3 && updateNotes.All(note => note.Kind.ToString() == "Update")
                    && updateNotes.Select(note => note.UserId).Order().SequenceEqual(new[] { assignee.UserId, follower.UserId, commenter.UserId }.Order()),
                    "task update notifies accepted followers once and omits actor");
                foreach (var account in accounts)
                {
                    var taskRows = Rows(await Inbox(account)).Where(row => row.Source == "task").Select(row => row.Id).Order().ToArray();
                    var expected = Notes().Where(note => note.UserId == account.UserId).Select(note => note.Id).Order().ToArray();
                    Check(taskRows.SequenceEqual(expected), "task inbox is recipient scoped for account " + Array.IndexOf(accounts, account));
                }
                var expectedUnread = Notes().Count(note => note.UserId == follower.UserId && !note.ReadAtUtc.HasValue);
                Badges(await Inbox(follower), expectedUnread, "desktop and mobile task badges count only the current user's unread items");
                var revokedIds = Notes().Where(note => note.UserId == follower.UserId).Select(note => note.Id).ToArray();
                using (var db = open()) new CollaborationService(db, creator).RemoveMember(projectId, follower.UserId);
                Check(Rows(await Inbox(follower)).All(row => row.Source != "task"), "removed member cannot see former project task notifications");
                Badges(await Inbox(follower), 0, "removed member unread badge excludes inaccessible project items");
                foreach (var id in revokedIds.Take(2))
                    Check(await Mark(follower, id) == HttpStatusCode.NotFound, "removed member cannot mark former notification as read");
                Check(Read(db => db.Tasks.AsNoTracking().Single(item => item.Id == task.Id).AssigneeId) is null,
                    "removal clears responsibility while preserving the task");
                using var anonymous = host.CreateSession();
                using var anonymousInbox = await anonymous.Client.GetAsync("/Notifications");
                Check(anonymousInbox.StatusCode == HttpStatusCode.Redirect, "anonymous notification inbox requires sign-in");
            }
            finally
            {
                foreach (var session in sessions.Values) session.Dispose();
                using var cleanup = open();
                await cleanup.Tasks.Where(item => item.ProjectId == projectId && item.Title.StartsWith(marker)).ExecuteDeleteAsync();
            }
        }
        Check(Read(db => db.Database.SqlQueryRaw<string>(BaselineSql).Single()) == baseline,
            "fixture cleanup preserves original tasks users invitations read tokens notifications and migration history");
        return count;
    }

    private sealed record NotificationRow(Guid Id, string Source, bool IsRead);

    private static List<NotificationRow> Rows(string html)
    {
        var rows = new List<NotificationRow>();
        foreach (Match match in Regex.Matches(html, "<[^>]+data-notification-id=\"([^\"]+)\"[^>]*>"))
        {
            var source = Regex.Match(match.Value, "data-notification-source=\"([^\"]+)\"").Groups[1].Value;
            if (Guid.TryParse(match.Groups[1].Value, out var id))
                rows.Add(new NotificationRow(id, source, Regex.IsMatch(match.Value, "\\bis-read\\b")));
        }
        return rows;
    }
}
