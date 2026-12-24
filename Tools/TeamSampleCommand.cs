using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SkiaSharp;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;
using static WorkFlow.Mvc.Tools.TeamSampleCatalog;

namespace WorkFlow.Mvc.Tools;

internal sealed class TeamSampleCommand(DbContextOptions<WorkFlowDbContext> options, string statePath)
{
    private sealed record LocalState(Guid SeedId, string PrimaryId, DateOnly LocalDate, string? DemoFingerprint = null)
    {
        public Guid Id(string key) =>
            new(SHA256.HashData(Encoding.UTF8.GetBytes($"{SeedId:N}/{key}")).AsSpan(0, 16));
        public string UserId(string alias) => alias == Primary ? PrimaryId : Id("user/" + alias).ToString("N");
    }

    private sealed record Actor(string UserId) : ICurrentUser;
    private sealed class SampleException(string message) : Exception(message);

    public static async Task<int> Run(WebApplication app, string connection, string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length != 2 || args[1] is not ("seed" or "status" or "cleanup") || !app.Environment.IsDevelopment())
                throw new SampleException("Örnek araç yalnız Development ortamında seed, status veya cleanup alanıyla çalışır.");
            var target = new NpgsqlConnectionStringBuilder(connection);
            if (target.Host is not ("localhost" or "127.0.0.1") || target.Port != 5433 || target.Database != "workflow_db")
                throw new SampleException("Örnek araç yerel 5433 portundaki ana workflow_db bağlantısı gerektirir.");
            await using var guard = new NpgsqlConnection(connection);
            await guard.OpenAsync();
            await using var mutex = new NpgsqlCommand("SELECT current_database() = 'workflow_db' AND pg_try_advisory_lock(198245117, 23)", guard);
            if (await mutex.ExecuteScalarAsync() is not true)
                throw new SampleException("Örnek çalışma alanı işlemi zaten kullanılıyor veya veritabanı eşleşmiyor.");

            var options = new DbContextOptionsBuilder<WorkFlowDbContext>().UseNpgsql(connection).Options;
            using (var schema = new WorkFlowDbContext(options))
                if ((await schema.Database.GetPendingMigrationsAsync()).Any())
                    throw new SampleException("Uygulanan şema sürümü mevcut kaynakla eşleşmiyor.");
            var path = Path.Combine(app.Environment.ContentRootPath, ".local-checkpoints", "team-sample", "state.json");
            var command = new TeamSampleCommand(options, path);
            using var scope = app.Services.CreateScope();
            var identity = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            return args[1] switch
            {
                "seed" => await command.Seed(identity),
                "status" => command.Report(command.ReadState()),
                _ => command.Cleanup(command.ReadState())
            };
        }
        catch (SampleException error) { Console.Error.WriteLine(error.Message); }
        catch (PostgresException error) { Console.Error.WriteLine($"Örnek çalışma alanı PostgreSQL hatası ({error.SqlState})."); }
        catch (Exception error)
        {
            var frame = new System.Diagnostics.StackTrace(error, true).GetFrames()
                .FirstOrDefault(item => item.GetMethod()?.DeclaringType?.FullName?.Contains(nameof(TeamSampleCommand)) == true);
            Console.Error.WriteLine($"Örnek çalışma alanı işlemi durdu ({error.GetType().Name}, satır {frame?.GetFileLineNumber()}).");
        }
        return 1;
    }

    private WorkFlowDbContext Open() => new(options);
    private static Actor As(LocalState state, string alias) => new(state.UserId(alias));
    private static Guid ProjectId(LocalState state, string code) => state.Id("project/" + code);
    private static Guid TaskId(LocalState state, string code, int index) => state.Id($"task/{code}/{index}");
    private static Guid InvitationId(LocalState state, InvitationPlan plan) =>
        state.Id($"invite/{plan.Project}/{plan.Recipient}");

    private LocalState ReadState()
    {
        if (!File.Exists(statePath)) throw new SampleException("Yerel örnek çalışma alanı kaydı bulunamadı.");
        var state = JsonSerializer.Deserialize<LocalState>(File.ReadAllText(statePath));
        if (state is null || state.SeedId == Guid.Empty || string.IsNullOrWhiteSpace(state.PrimaryId) ||
            Accounts.Any(account => state.UserId(account.Alias) == state.PrimaryId))
            throw new SampleException("Yerel örnek çalışma alanı kaydı geçersiz.");
        return state;
    }

    private void SaveState(LocalState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        var temporary = statePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state));
        File.Move(temporary, statePath, overwrite: true);
    }

    private async Task<int> Seed(UserManager<ApplicationUser> identity)
    {
        using var database = Open();
        var state = File.Exists(statePath) ? ReadState() : StartState(database);
        var passwords = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(Console.OpenStandardInput());
        if (passwords is null || passwords.Count != Accounts.Length ||
            Accounts.Any(account => !passwords.TryGetValue(account.Alias, out var password) || string.IsNullOrWhiteSpace(password)))
            throw new SampleException("Yerel şifreli giriş paketinde beş örnek hesabın parolası bulunmalı.");
        if (state.DemoFingerprint is not null)
        {
            Console.WriteLine("Mevcut örnek çalışma alanı yeniden kullanıldı.");
            return Report(state);
        }
        var preserved = Fingerprint(database, state, demo: false);
        await CreateAccounts(state, identity, passwords);
        ValidateProjectsAndTasks(state, database);
        CreateProjects(state);
        CreateInvitations(state);
        CreateTasks(state);
        await CreateConversation(state);
        if (Fingerprint(database, state, demo: false) != preserved)
            throw new SampleException("Örnek dışı kayıtların doğrulama özeti farklı. Değişiklikler incelenmeli.");
        var result = Report(state, verify: true);
        SaveState(state with { DemoFingerprint = Fingerprint(database, state, demo: true) });
        Console.WriteLine("Örnek dışı hesap, görev, proje, üyelik, davet ve WF sayaç kayıtları eşleşti.");
        return result;
    }

    private LocalState StartState(WorkFlowDbContext db)
    {
        var existing = db.Users.AsNoTracking().Select(user => user.Id).Take(2).ToArray();
        if (existing.Length != 1)
            throw new SampleException("İlk kurulum için ana hesabın tekil olarak belirlenmesi gerekiyor.");
        var state = new LocalState(Guid.NewGuid(), existing[0], TaskDates.LocalDate(DateTime.UtcNow));
        if (Projects.Any(plan => db.Projects.Any(project => project.Code == plan.Code || project.TaskCodePrefix == plan.Code)))
            throw new SampleException("Örnek proje kodlarından biri mevcut kayıtta kullanılıyor.");
        var emails = Accounts.Select(account => account.Email.ToUpperInvariant()).ToArray();
        if (db.Users.Any(user => emails.Contains(user.NormalizedEmail)))
            throw new SampleException("Örnek e-posta adreslerinden biri mevcut kayıtta kullanılıyor.");
        SaveState(state);
        return state;
    }

    private static async Task CreateAccounts(LocalState state, UserManager<ApplicationUser> identity,
        IReadOnlyDictionary<string, string> passwords)
    {
        foreach (var blueprint in Accounts)
        {
            var userId = state.UserId(blueprint.Alias);
            var user = await identity.FindByIdAsync(userId);
            if (user is null)
            {
                if (await identity.FindByEmailAsync(blueprint.Email) is not null)
                    throw new SampleException("Örnek e-posta mevcut farklı bir hesaba ait.");
                user = new ApplicationUser
                {
                    Id = userId, UserName = blueprint.Email, Email = blueprint.Email, DisplayName = blueprint.Name,
                    AboutMe = blueprint.Specialty, JoinedAtUtc = DateTimeOffset.UtcNow, LockoutEnabled = true,
                    EmailConfirmed = true // Bu komut yalnız yerel sentetik örnek hesapları oluşturur.
                };
                if (!(await identity.CreateAsync(user, passwords[blueprint.Alias])).Succeeded)
                    throw new SampleException("Identity örnek hesabı oluşturamadı.");
            }
            if (!string.Equals(user.Email, blueprint.Email, StringComparison.OrdinalIgnoreCase) ||
                !await identity.CheckPasswordAsync(user, passwords[blueprint.Alias]))
                throw new SampleException("Örnek hesabın kimliği veya yerel giriş bilgisi eşleşmiyor.");
        }
    }

    private static void ValidateProjectsAndTasks(LocalState state, WorkFlowDbContext db)
    {
        foreach (var plan in Projects)
        {
            var projectId = ProjectId(state, plan.Code);
            if (db.Projects.Any(project => project.Id != projectId && (project.Code == plan.Code || project.TaskCodePrefix == plan.Code)) ||
                db.Projects.Any(project => project.Id == projectId &&
                    (project.OwnerId != state.UserId(plan.Owner) || project.TaskCodePrefix != plan.Code)))
                throw new SampleException("Örnek proje kimliği veya kodu farklı bir kayda ait.");
            for (var index = 0; index < plan.Titles.Length; index++)
            {
                var taskId = TaskId(state, plan.Code, index);
                if (db.Tasks.Any(task => task.Id == taskId && task.ProjectId != projectId))
                    throw new SampleException("Örnek görev kimliği farklı bir projede kullanılıyor.");
            }
        }
    }

    private void CreateProjects(LocalState state)
    {
        foreach (var plan in Projects)
        {
            using var db = Open();
            var id = ProjectId(state, plan.Code);
            if (!db.Projects.Any(project => project.Id == id))
                new ProjectService(db, As(state, plan.Owner)).Create(id, plan.Name,
                    "WorkFlow V2.3 için kurgusal ekip çalışma alanı.", plan.Code, plan.Color, plan.Icon);
        }
    }

    private void CreateInvitations(LocalState state)
    {
        foreach (var plan in Invitations)
        {
            using var db = Open();
            var projectId = ProjectId(state, plan.Project);
            var id = InvitationId(state, plan);
            var invitee = state.UserId(plan.Recipient);
            var sender = state.UserId(plan.Sender);
            var invitation = db.ProjectInvitations.AsNoTracking().SingleOrDefault(item => item.Id == id);
            if (invitation is null)
            {
                var email = db.Users.Where(user => user.Id == invitee).Select(user => user.Email).Single();
                if (email is null) throw new SampleException("Davet adresi bulunamadı.");
                invitation = new CollaborationService(db, As(state, plan.Sender)).Invite(id, projectId, email, plan.Role);
            }
            if (invitation.ProjectId != projectId || invitation.InviteeId != invitee ||
                invitation.InvitedById != sender || invitation.Role != plan.Role)
                throw new SampleException("Örnek davet kimliği farklı bir kayda ait.");
            if (invitation.Status == InvitationStatus.Pending && plan.Status != InvitationStatus.Pending)
                if (!new CollaborationService(db, As(state, plan.Recipient)).Respond(id, plan.Status == InvitationStatus.Accepted))
                    throw new SampleException("Örnek davet yanıtlanamadı.");
        }
    }

    private void CreateTasks(LocalState state)
    {
        foreach (var plan in Projects)
        {
            var projectId = ProjectId(state, plan.Code);
            for (var index = 0; index < plan.Titles.Length; index++)
            {
                using var db = Open();
                var id = TaskId(state, plan.Code, index);
                if (db.Tasks.Any(task => task.Id == id)) continue;
                var actor = As(state, plan.Contributors[index % plan.Contributors.Length]);
                var assignee = plan.Assignees[index % plan.Assignees.Length];
                var task = new TaskItem(id, plan.Titles[index],
                    $"Çalışmayı tamamla ve sonuçları {plan.Name} ekibiyle paylaş. Çıktıya doğrulama notu ekle.",
                    (Priority)(index % 4), (Status)(index % 3))
                {
                    AssigneeId = (plan.Code == "EKIPAPI" && index == 0) || assignee.Length == 0 ? null : state.UserId(assignee),
                    DueDate = index % 5 == 4 ? null : TaskDates.ToUtc(state.LocalDate.AddDays(index * 2 - 5))
                };
                new TaskService(db, actor).GorevEkle(task, projectId);
            }
        }
    }

    private async Task CreateConversation(LocalState state)
    {
        var task = TaskId(state, "EKIPAPI", 0);
        using (var db = Open())
        {
            var current = db.Tasks.AsNoTracking().Single(item => item.Id == task);
            if (current.AssigneeId is null)
                new TaskService(db, As(state, "deniz")).Assign(task, state.PrimaryId);
        }
        using (var db = Open()) new TaskWorkspaceService(db, As(state, Primary)).SetFollowing(task, true);
        var primaryLabel = PrimaryLabel(state);
        AddComment(state, task, "elif", "review", "Sürüm planı hazır. Geri alma adımını hazırlık listesine ekledim.");
        AddComment(state, task, "mert", "mention", $"@{primaryLabel} yük testi için eşik değerini birlikte netleştirelim.", [state.PrimaryId, state.PrimaryId]);
        using (var db = Open())
            if (db.Tasks.Any(item => item.Id == task && item.Status == Status.Todo))
                new TaskService(db, As(state, "deniz")).GorevDurumunuGuncelle(task, Status.InProgress);

        var web = TaskId(state, "EKIPWEB", 1);
        var data = TaskId(state, "EKIPVERI", 2);
        using (var db = Open()) new TaskWorkspaceService(db, As(state, "arda")).SetFollowing(web, true);
        AddComment(state, web, "selin", "mobile", "Mobil yerleşimde form alanları ve klavye odağı doğrulandı.");
        AddComment(state, data, "mert", "quality", "Boş aktarım ve yinelenen olaylar için kontrol senaryoları hazır.");
        await Attach(state, task, "elif", "surum-kontrol-listesi.txt",
            Encoding.UTF8.GetBytes("Örnek kontrol listesi\n- Yük testi\n- Geri alma adımı\n- Sürüm duyurusu\n"));
        await Attach(state, web, "arda", "mobil-akis-ornek.png", SampleImage());
        await Attach(state, data, "selin", "veri-kalite-notlari.txt",
            Encoding.UTF8.GetBytes("Kurgusal veri kalite kontrolü\nTekil kayıt, şema ve gecikme kontrolleri.\n"));
        using (var db = Open())
        {
            var inbox = new TaskWorkspaceService(db, As(state, Primary));
            var assignment = db.TaskNotifications.FirstOrDefault(note => note.TaskId == task &&
                note.UserId == state.PrimaryId && note.Kind == TaskNotificationKind.Assignment);
            if (assignment is not null) inbox.MarkRead(assignment.Id);
            var accepted = Invitations.First(plan => plan.Sender == Primary && plan.Status == InvitationStatus.Accepted);
            inbox.MarkRead(InvitationId(state, accepted), InvitationInbox.Response);
        }
    }

    private string PrimaryLabel(LocalState state)
    {
        using var db = Open();
        return db.Users.Where(user => user.Id == state.PrimaryId)
            .Select(user => user.DisplayName ?? user.UserName ?? "Kullanıcı").Single();
    }

    private void AddComment(LocalState state, Guid task, string author, string slot, string body, string[]? mentions = null)
    {
        using var db = Open();
        var id = state.Id("comment/" + slot);
        if (!db.TaskComments.Any(item => item.Id == id))
            new TaskWorkspaceService(db, As(state, author)).AddComment(id, task, body, mentions ?? []);
    }

    private async Task Attach(LocalState state, Guid task, string author, string name, byte[] bytes)
    {
        using var db = Open();
        var id = state.Id("attachment/" + name);
        if (db.TaskAttachments.Any(item => item.Id == id)) return;
        using var stream = new MemoryStream(bytes);
        var form = new FormFile(stream, 0, bytes.Length, "file", name);
        var content = await TaskAttachmentContent.ReadAsync(form, CancellationToken.None);
        new TaskWorkspaceService(db, As(state, author)).Upload(task, content, id);
    }

    private static byte[] SampleImage()
    {
        using var surface = SKSurface.Create(new SKImageInfo(480, 260));
        var canvas = surface.Canvas;
        canvas.Clear(SKColor.Parse("#EEF2FF"));
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(55, 22, 425, 238), 14, 14, paint);
        paint.Color = SKColor.Parse("#4338CA");
        canvas.DrawRoundRect(new SKRect(82, 48, 230, 64), 5, 5, paint);
        paint.Color = SKColor.Parse("#CBD5E1");
        for (var row = 0; row < 3; row++)
            canvas.DrawRoundRect(new SKRect(82, 86 + row * 31, 398, 105 + row * 31), 4, 4, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private int Report(LocalState state, bool verify = false)
    {
        using var db = Open();
        var projectIds = Projects.Select(plan => ProjectId(state, plan.Code)).ToArray();
        var invitationIds = Invitations.Select(plan => InvitationId(state, plan)).ToArray();
        var sampleUsers = Accounts.Select(account => state.UserId(account.Alias)).ToArray();
        var users = db.Users.Count(user => sampleUsers.Contains(user.Id));
        var projects = db.Projects.Count(project => projectIds.Contains(project.Id));
        var taskIds = db.Tasks.Where(task => projectIds.Contains(task.ProjectId)).Select(task => task.Id).ToArray();
        var tasks = taskIds.Length;
        var remaining = db.ProjectInvitations.AsNoTracking().Where(item => invitationIds.Contains(item.Id)).ToList();
        var notes = new TaskWorkspaceService(db, As(state, Primary)).Notifications()
            .Where(item => item.Source == "task" ? taskIds.Contains(item.TargetId) : invitationIds.Contains(item.Id)).ToList();
        var commentCount = db.TaskComments.Count(item => taskIds.Contains(item.TaskId));
        var fileCount = db.TaskAttachments.Count(item => taskIds.Contains(item.TaskId));
        var followCount = db.TaskFollowers.Count(item => taskIds.Contains(item.TaskId));
        Console.WriteLine($"Örnek ortam: {users} hesap, {projects} proje, {tasks} görev, {commentCount} yorum, {fileCount} ek, {followCount} takip.");
        Console.WriteLine($"Davetler: {remaining.Count(item => item.Status == InvitationStatus.Accepted)} kabul, " +
            $"{remaining.Count(item => item.Status == InvitationStatus.Rejected)} ret, {remaining.Count(item => item.Status == InvitationStatus.Pending)} bekleyen.");
        Console.WriteLine($"Ana hesabın örnek bildirimleri: {notes.Count(item => item.IsRead)} okunmuş, {notes.Count(item => !item.IsRead)} okunmamış.");
        if (!verify) return 0;

        var roleIds = db.ProjectMembers.Where(member => projectIds.Contains(member.ProjectId) && member.UserId == state.PrimaryId)
            .Select(member => member.Role).ToArray();
        var topTask = TaskId(state, "EKIPAPI", 0);
        var taskNotes = db.TaskNotifications.AsNoTracking().Where(item => item.TaskId == topTask && item.UserId == state.PrimaryId).ToList();
        var kinds = taskNotes.Select(item => item.Kind).Distinct().ToHashSet();
        if (users != 5 || projects != 3 || tasks != 30 || commentCount != 4 || fileCount != 3 || followCount != 2 ||
            !Invitations.All(plan => remaining.Any(item => item.Id == InvitationId(state, plan) && item.Status == plan.Status)) ||
            !roleIds.ToHashSet().SetEquals([ProjectRole.Owner, ProjectRole.Admin, ProjectRole.Viewer]) ||
            !kinds.SetEquals([TaskNotificationKind.Assignment, TaskNotificationKind.Comment, TaskNotificationKind.Mention, TaskNotificationKind.Update]) ||
            taskNotes.Count != 5 || !notes.Any(item => item.IsRead) || !notes.Any(item => !item.IsRead) ||
            db.TaskNotifications.Any(item => taskIds.Contains(item.TaskId) && item.ActorId == item.UserId) ||
            new TaskService(db, As(state, "arda")).GorevGetir(topTask) is not null ||
            new TaskService(db, As(state, Primary)).GorevGetir(TaskId(state, "EKIPVERI", 1))?.Permissions.CanEditTask != false)
            throw new SampleException("Örnek rol, davet veya bildirim senaryosu beklenen durumla eşleşmiyor.");
        Console.WriteLine("Örnek atama, yorum, mention, takip, davet, Viewer ve proje izolasyonu doğrulandı.");
        return 0;
    }

    private int Cleanup(LocalState state)
    {
        if (state.DemoFingerprint is null) throw new SampleException("Temizlik için tamamlanmış örnek çalışma alanı kaydı gerekiyor.");
        using var db = Open();
        using var transaction = db.Database.BeginTransaction();
        var projects = Projects.Select(plan => ProjectId(state, plan.Code)).ToArray();
        db.Database.ExecuteSqlInterpolated($"SELECT \"Id\" FROM \"Projects\" WHERE \"Id\" = ANY({projects}) ORDER BY \"Id\" FOR UPDATE");
        var preserved = Fingerprint(db, state, demo: false);
        if (Fingerprint(db, state, demo: true) != state.DemoFingerprint)
            throw new SampleException("Örnek çalışma alanında sonradan eklenen veya değiştirilen veri var. Temizlik durduruldu.");

        var invitationKeys = Invitations.Select(plan => InvitationId(state, plan).ToString()).ToArray();
        var users = Accounts.Select(account => state.UserId(account.Alias)).ToArray();
        db.UserTokens.Where(token => invitationKeys.Contains(token.Name) &&
            (token.LoginProvider == InvitationInbox.IncomingProvider || token.LoginProvider == InvitationInbox.ResponseProvider)).ExecuteDelete();
        db.Tasks.Where(task => projects.Contains(task.ProjectId)).ExecuteDelete();
        db.ProjectInvitations.Where(invitation => projects.Contains(invitation.ProjectId)).ExecuteDelete();
        db.ProjectMembers.Where(member => projects.Contains(member.ProjectId)).ExecuteDelete();
        db.Projects.Where(project => projects.Contains(project.Id)).ExecuteDelete();
        db.Users.Where(user => users.Contains(user.Id)).ExecuteDelete();
        if (Fingerprint(db, state, demo: false) != preserved)
            throw new SampleException("Temizlik dışı kayıtların doğrulama özeti farklı. İşlem geri alındı.");
        transaction.Commit();
        SaveState(state with { DemoFingerprint = null });
        Console.WriteLine("Örnek çalışma alanı temizlendi. Kapsam dışı kayıtlar eşleşti.");
        return 0;
    }

    private static string Fingerprint(WorkFlowDbContext db, LocalState state, bool demo)
    {
        const string sql = """
            WITH scoped_tasks AS (
              SELECT "Id" FROM "Tasks" WHERE ("ProjectId" = ANY(@projects)) = @demo
            )
            SELECT md5(jsonb_build_object(
               'tasks',(SELECT jsonb_agg(to_jsonb(t) ORDER BY t."Id") FROM "Tasks" t JOIN scoped_tasks x ON t."Id" = x."Id"),
               'projects',(SELECT jsonb_agg(to_jsonb(p) ORDER BY "Id") FROM "Projects" p WHERE ("Id" = ANY(@projects)) = @demo),
               'users',(SELECT jsonb_agg(CASE WHEN @demo THEN jsonb_build_array("Id","NormalizedEmail","DisplayName")
                     ELSE to_jsonb(u) END ORDER BY "Id") FROM "AspNetUsers" u WHERE ("Id" = ANY(@users)) = @demo),
               'members',(SELECT jsonb_agg(to_jsonb(m) ORDER BY "ProjectId","UserId") FROM "ProjectMembers" m WHERE ("ProjectId" = ANY(@projects)) = @demo),
               'invitations',(SELECT jsonb_agg(to_jsonb(i) ORDER BY "Id") FROM "ProjectInvitations" i WHERE ("ProjectId" = ANY(@projects)) = @demo),
               'comments',(SELECT jsonb_agg(to_jsonb(c) ORDER BY c."Id") FROM "TaskComments" c JOIN scoped_tasks x ON c."TaskId" = x."Id"),
               'activity',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a."Id") FROM "TaskActivities" a JOIN scoped_tasks x ON a."TaskId" = x."Id"),
               'files',(SELECT jsonb_agg(to_jsonb(f) ORDER BY f."Id") FROM "TaskAttachments" f JOIN scoped_tasks x ON f."TaskId" = x."Id"),
               'followers',(SELECT jsonb_agg(to_jsonb(f) ORDER BY f."TaskId",f."UserId") FROM "TaskFollowers" f JOIN scoped_tasks x ON f."TaskId" = x."Id"),
               'notes',(SELECT jsonb_agg(CASE WHEN @demo THEN to_jsonb(n)-'ReadAtUtc'
                     ELSE to_jsonb(n) END ORDER BY n."Id") FROM "TaskNotifications" n JOIN scoped_tasks x ON n."TaskId" = x."Id"),
               'auth_tokens',CASE WHEN @demo THEN NULL ELSE (SELECT jsonb_agg(to_jsonb(k) ORDER BY "UserId","LoginProvider","Name")
                     FROM "AspNetUserTokens" k WHERE NOT ("UserId" = ANY(@users)) AND NOT
                        ("Name" = ANY(@invites) AND "LoginProvider" = ANY(@providers))) END,
               'wf_sequence',CASE WHEN @demo THEN NULL ELSE (SELECT jsonb_build_array(last_value,is_called) FROM "TaskCodeSequence") END
            )::text) AS "Value"
            """;
        return db.Database.SqlQueryRaw<string>(sql,
            new NpgsqlParameter("projects", Projects.Select(plan => ProjectId(state, plan.Code)).ToArray()),
            new NpgsqlParameter("users", Accounts.Select(account => state.UserId(account.Alias)).ToArray()),
            new NpgsqlParameter("invites", Invitations.Select(plan => InvitationId(state, plan).ToString()).ToArray()),
            new NpgsqlParameter("providers", new[] { InvitationInbox.IncomingProvider, InvitationInbox.ResponseProvider }),
            new NpgsqlParameter("demo", demo)).Single();
    }
}
