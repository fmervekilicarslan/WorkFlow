using System.Text.RegularExpressions;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WorkFlow.Mvc.Data;

internal static class TestDatabase
{
    public const string ConnectionVariable = "WORKFLOW_TEST_CONNECTION";
    private const string CollaborationMigration = "20261207072351_AddProjectCollaboration";
    private const string WorkspaceMigration = "20261207183050_AddTaskWorkspace";
    private static readonly string[] FeatureMigrations = ["20261222131209_AddSubtasks", "20261222131352_AddTaskKind"];

    public static NpgsqlConnectionStringBuilder Validate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("An explicit WORKFLOW_TEST_CONNECTION is required; User Secrets are never used.");
        NpgsqlConnectionStringBuilder connection;
        System.Data.Common.DbConnectionStringBuilder supplied;
        try
        {
            supplied = new() { ConnectionString = value };
            connection = new(value);
        }
        catch (ArgumentException) { throw new InvalidOperationException("Invalid test connection configuration."); }
        var allowed = new[] { "Host", "Port", "Database", "Username", "Password" };
        if (supplied.Keys.Cast<string>().Any(key => !allowed.Contains(key, StringComparer.OrdinalIgnoreCase)) ||
            !supplied.ContainsKey("Port") || connection.Port is < 1 or > 65535 ||
            connection.Host is not ("localhost" or "127.0.0.1") ||
            !Regex.IsMatch(connection.Database ?? "", "^workflow_test_[a-f0-9]{32}$") ||
            connection.Username != connection.Database || string.IsNullOrWhiteSpace(connection.Password))
            throw new InvalidOperationException("Refusing unsafe or ambiguous test target. A unique local test database and matching dedicated role are required.");
        connection.IncludeErrorDetail = false;
        connection.Timeout = 10;
        return connection;
    }

    public static async Task<NpgsqlConnectionStringBuilder> VerifiedConnection()
    {
        var connection = Validate(Environment.GetEnvironmentVariable(ConnectionVariable));
        await using var db = new NpgsqlConnection(connection.ConnectionString);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT current_database() = @database AND current_user = @role
                AND NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls OR r.rolinherit)
                AND d.datdba = r.oid
                AND NOT EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid)
                AND NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'workflow_db' AND datdba = r.oid)
            FROM pg_roles r JOIN pg_database d ON d.datname = current_database()
            WHERE r.rolname = current_user
            """, db);
        command.Parameters.AddWithValue("database", connection.Database!);
        command.Parameters.AddWithValue("role", connection.Username!);
        if (await command.ExecuteScalarAsync() is not true)
            throw new InvalidOperationException("Test database identity, ownership or role isolation check failed.");
        Console.WriteLine("PASS: Connected database and dedicated role verified; no administrative privileges or role memberships.");
        return connection;
    }

    public static async Task Prepare()
    {
        var connection = await VerifiedConnection();
        WorkFlowDbContext Open() => new(new DbContextOptionsBuilder<WorkFlowDbContext>().UseNpgsql(connection.ConnectionString).Options);
        using (var existing = Open())
        {
            var empty = await existing.Database.SqlQueryRaw<bool>("""
                SELECT NOT EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = 'public'::regnamespace) AS "Value"
                """).SingleAsync();
            if (empty)
            {
                await existing.GetService<IMigrator>().MigrateAsync("20261109075834_AddPersistentTaskCodes");
                Console.WriteLine("PASS: Empty isolated database initialized for legacy migration checks.");
            }
            var hasProjects = await existing.Database.SqlQueryRaw<bool>("SELECT to_regclass('public.\"Projects\"') IS NOT NULL AS \"Value\"").SingleAsync();
            if (hasProjects)
            {
                var applied = await existing.Database.GetAppliedMigrationsAsync();
                if (applied.Contains(WorkspaceMigration))
                {
                    await PrepareFeatureMigrations(connection, Open);
                    return;
                }
                if (!applied.Contains("20261130084536_UseShortDefaultProjectCodes"))
                    await PrepareProjectCodeMigration(connection, Open);
                if (!applied.Contains(CollaborationMigration))
                    await PrepareCollaborationMigration(connection, Open);
                await PrepareTaskWorkspaceMigration(Open);
                await PrepareFeatureMigrations(connection, Open);
                return;
            }
        }
        var count = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException(label); count++; Console.WriteLine("PASS: Test migration " + label); }
        await using var raw = new NpgsqlConnection(connection.ConnectionString); await raw.OpenAsync();
        async Task<string> Scalar(string sql)
        { await using var cmd = new NpgsqlCommand(sql, raw); return (await cmd.ExecuteScalarAsync())?.ToString() ?? ""; }
        const string SnapshotSql = "SELECT COALESCE(jsonb_agg(to_jsonb(t) - ARRAY['OwnerId','ProjectId','TaskCodePrefix','AssigneeId','Version','Kind'] ORDER BY t.\"Id\"), '[]'::jsonb)::text FROM \"Tasks\" t";
        const string UsersSnapshotSql = """
            SELECT CASE WHEN to_regclass('public."AspNetUsers"') IS NULL THEN 'missing' ELSE 'present' END
            """;
        const string LegacyUserFieldsSql = """
            SELECT COALESCE(jsonb_agg(to_jsonb(u) - ARRAY['AboutMe','JoinedAtUtc','PhotoData','PhotoKey'] ORDER BY u."Id"), '[]'::jsonb)::text FROM "AspNetUsers" u
            """;
        const string SequenceSql = "SELECT last_value::text || ':' || is_called::text FROM \"TaskCodeSequence\"";
        var original = await Scalar(SnapshotSql);
        var existingIdentity = await Scalar(UsersSnapshotSql) == "present";
        var legacyUserId = Guid.NewGuid().ToString("N");
        string? accountsBefore = null;
        var legacyUserInserted = false;
        var id = Guid.NewGuid(); var marker = "AUTH-MIGRATION-" + id.ToString("N");
        var ownedId = Guid.NewGuid();
        var inserted = false;
        try
        {
            if (existingIdentity)
            {
                await using var insertUser = new NpgsqlCommand("""
                    INSERT INTO "AspNetUsers" ("Id","UserName","EmailConfirmed","PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount")
                    VALUES (@id,'legacy-profile-fixture',false,false,false,false,0)
                    """, raw);
                insertUser.Parameters.AddWithValue("id", legacyUserId);
                await insertUser.ExecuteNonQueryAsync();
                legacyUserInserted = true;
                accountsBefore = await Scalar(LegacyUserFieldsSql);
            }
            await using (var insert = new NpgsqlCommand("INSERT INTO \"Tasks\" (\"Id\",\"Title\",\"Description\",\"Status\",\"Priority\",\"CreatedDate\",\"DueDate\") VALUES (@id,@title,@description,1,3,@created,@due)", raw))
            {
                insert.Parameters.AddWithValue("id", id); insert.Parameters.AddWithValue("title", marker);
                insert.Parameters.AddWithValue("description", "Owned migration preservation fixture");
                insert.Parameters.AddWithValue("created", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
                insert.Parameters.AddWithValue("due", new DateTime(2028, 2, 28, 21, 0, 0, DateTimeKind.Utc));
                await insert.ExecuteNonQueryAsync(); inserted = true;
            }
            if (legacyUserInserted)
            {
                await using var insertOwned = new NpgsqlCommand("INSERT INTO \"Tasks\" (\"Id\",\"Title\",\"Description\",\"Status\",\"Priority\",\"CreatedDate\",\"OwnerId\") VALUES (@id,@title,'owned preservation fixture',0,1,@created,@owner)", raw);
                insertOwned.Parameters.AddWithValue("id", ownedId); insertOwned.Parameters.AddWithValue("title", marker + " owned");
                insertOwned.Parameters.AddWithValue("created", DateTime.UtcNow); insertOwned.Parameters.AddWithValue("owner", legacyUserId);
                await insertOwned.ExecuteNonQueryAsync();
            }
            var legacySnapshot = await Scalar(SnapshotSql); var sequence = await Scalar(SequenceSql);
            using (var db = Open()) await db.Database.MigrateAsync();
            Check(await Scalar(SnapshotSql) == legacySnapshot, "every pre-existing task field, Guid, permanent code and timestamp survives Identity migration");
            Check(await Scalar(SequenceSql) == sequence, "Identity migration leaves task sequence unchanged");
            if (legacyUserInserted)
            {
                Check(await Scalar(LegacyUserFieldsSql) == accountsBefore, "profile migration preserves all original Identity fields");
                using var db = Open();
                var legacyUser = await db.Users.AsNoTracking().SingleAsync(u => u.Id == legacyUserId);
                Check(legacyUser is { AboutMe: null, JoinedAtUtc: null, PhotoData: null, PhotoKey: null },
                    "existing account gets no manufactured membership date or photo");
            }
            string legacyCode;
            using (var db = Open())
            {
                var legacy = await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id); legacyCode = legacy.Code;
                Check(legacy.OwnerId is null, "legacy fixture remains unowned rather than assigned to an account");
                var quarantine = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == legacy.ProjectId);
                Check(quarantine.OwnerId is null && legacy.TaskCodePrefix == "WF", "unowned legacy task is isolated in a restricted project with its WF code preserved");
                Check(!await db.Tasks.AnyAsync(t => t.ProjectId == Guid.Empty), "migration assigns every legacy task to a project");
                Check(!await db.Tasks.Join(db.Projects, t => t.ProjectId, p => p.Id, (t, p) => new { t.OwnerId, ProjectOwner = p.OwnerId })
                    .AnyAsync(item => item.OwnerId != null && item.OwnerId != item.ProjectOwner), "owned legacy tasks remain with projects belonging to their existing owners");
                if (legacyUserInserted)
                {
                    var owned = await db.Tasks.Include(t => t.Project).AsNoTracking().SingleAsync(t => t.Id == ownedId);
                    Check(owned.OwnerId == legacyUserId && owned.Project is { IsDefault: true } && owned.Project.OwnerId == legacyUserId
                        && owned.TaskCodePrefix == "WF", "owned legacy fixture gets its user's default project and keeps its WF prefix");
                }
            }
            await using var host = await TestAuthHost.Start(connection.ConnectionString);
            await using var a = await TestAccount.Create(Open); await using var b = await TestAccount.Create(Open);
            foreach (var account in new[] { a, b })
            {
                using var session = host.CreateSession(); await host.SignIn(session, account);
                foreach (var path in new[] { "/Tasks?view=list&Filter.Search=", "/Tasks?view=board&Filter.Search=", "/Calendar?view=day&date=2028-02-29&Filter.Search=" })
                {
                    var html = await session.Client.GetStringAsync(path + marker);
                    Check(!html.Contains(id.ToString()) && !html.Contains(legacyCode), "legacy task is hidden from a real user's list, board or calendar");
                }
                using var details = await session.Client.GetAsync("/Tasks/Details/" + id);
                Check(details.StatusCode == HttpStatusCode.NotFound, "legacy task direct details access is denied for a real user");
            }
        }
        finally
        {
            if (inserted)
            {
                await using var delete = new NpgsqlCommand("DELETE FROM \"Tasks\" WHERE (\"Id\"=@id OR \"Id\"=@ownedId) AND \"Title\" LIKE @title", raw);
                delete.Parameters.AddWithValue("id", id); delete.Parameters.AddWithValue("ownedId", ownedId); delete.Parameters.AddWithValue("title", marker + "%"); await delete.ExecuteNonQueryAsync();
            }
            if (legacyUserInserted)
            {
                using (var cleanup = Open()) await TestAccount.CleanupProjects(cleanup, [legacyUserId]);
                await using var deleteUser = new NpgsqlCommand("DELETE FROM \"AspNetUsers\" WHERE \"Id\"=@id AND \"UserName\"='legacy-profile-fixture'", raw);
                deleteUser.Parameters.AddWithValue("id", legacyUserId);
                await deleteUser.ExecuteNonQueryAsync();
            }
            Check(await Scalar(SnapshotSql) == original, "owned migration fixture cleaned; all original task fields preserved");
        }
        Console.WriteLine($"{count} isolated migration preservation checks passed. No live migration was attempted.");
    }

    private static async Task PrepareProjectCodeMigration(NpgsqlConnectionStringBuilder connection, Func<WorkFlowDbContext> open)
    {
        using (var current = open())
        {
            if (!(await current.Database.GetPendingMigrationsAsync()).Any())
            {
                Console.WriteLine("PASS: No pending test migration; existing project schema retained without fixture writes.");
                return;
            }
        }
        var count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            count++;
            Console.WriteLine("PASS: Project code migration " + label);
        }
        await using var raw = new NpgsqlConnection(connection.ConnectionString);
        await raw.OpenAsync();
        async Task<string> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, raw);
            return (await command.ExecuteScalarAsync())?.ToString() ?? "";
        }
        const string taskSnapshot = "SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t.\"Id\"), '[]'::jsonb)::text FROM \"Tasks\" t";
        const string projectSnapshot = "SELECT COALESCE(jsonb_agg(to_jsonb(p)-'Code' ORDER BY p.\"Id\"), '[]'::jsonb)::text FROM \"Projects\" p";
        const string sequenceSnapshot = "SELECT last_value::text || ':' || is_called::text FROM \"TaskCodeSequence\"";
        const string usersSnapshot = "SELECT COALESCE(jsonb_agg(to_jsonb(u) ORDER BY u.\"Id\"), '[]'::jsonb)::text FROM \"AspNetUsers\" u";
        const string membersSnapshot = "SELECT COALESCE(jsonb_agg(to_jsonb(m) ORDER BY m.\"ProjectId\", m.\"UserId\"), '[]'::jsonb)::text FROM \"ProjectMembers\" m";
        var tasksBefore = await Scalar(taskSnapshot);
        var projectsBefore = await Scalar(projectSnapshot);
        var usersBefore = await Scalar(usersSnapshot);
        var membersBefore = await Scalar(membersSnapshot);
        await using (var a = await TestAccount.Create(open))
        await using (var b = await TestAccount.Create(open))
        await using (var c = await TestAccount.Create(open))
        {
            var marker = "WF-CODE-MIGRATION-" + Guid.NewGuid().ToString("N");
            var firstId = Guid.NewGuid();
            var secondId = Guid.NewGuid();
            var renamedId = Guid.NewGuid();
            var renamedCode = "RENAMED" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            using (var setup = open())
            {
                setup.Projects.AddRange(
                    new WorkFlow.Mvc.Models.Project(marker) { Id = firstId, OwnerId = a.UserId, IsDefault = true, Code = "WFDEFAULT" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(a.UserId)))[..20], TaskCodePrefix = "WF" },
                    new WorkFlow.Mvc.Models.Project(marker + " second") { Id = secondId, OwnerId = b.UserId, IsDefault = true, Code = "WFDEFAULT" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(b.UserId)))[..20], TaskCodePrefix = "WF" },
                    new WorkFlow.Mvc.Models.Project(marker + " renamed") { Id = renamedId, OwnerId = c.UserId, IsDefault = true, Code = renamedCode, TaskCodePrefix = "WF" });
                await setup.SaveChangesAsync();
                foreach (var (owner, projectId) in new[] { (a.UserId, firstId), (b.UserId, secondId) })
                {
                    var task = new WorkFlow.Mvc.Models.TaskItem(marker, "Preserve every task field", WorkFlow.Mvc.Enums.Priority.Critical, WorkFlow.Mvc.Enums.Status.InProgress)
                    { ProjectId = projectId, DueDate = WorkFlow.Mvc.Services.TaskDates.ToUtc(new DateOnly(2028, 2, 29)) };
                    task.AssignOwner(owner);
                    await InsertTaskWithoutVersion(setup, task, allocateCode: true);
                }
            }
            try
            {
                var tasksWithFixtures = await Scalar(taskSnapshot);
                var projectsWithFixtures = await Scalar(projectSnapshot);
                var sequence = await Scalar(sequenceSnapshot);
                var usersWithFixtures = await Scalar(usersSnapshot);
                var membersWithFixtures = await Scalar(membersSnapshot);
                using (var migrate = open()) await migrate.GetService<IMigrator>().MigrateAsync("20261130084536_UseShortDefaultProjectCodes");
                Check(await Scalar(taskSnapshot) == tasksWithFixtures, "all task fields, identifiers and permanent codes remain identical");
                Check(await Scalar(projectSnapshot) == projectsWithFixtures, "all project fields except the designated display code remain identical");
                Check(await Scalar(sequenceSnapshot) == sequence, "WF task sequence is unchanged");
                Check(await Scalar(usersSnapshot) == usersWithFixtures && await Scalar(membersSnapshot) == membersWithFixtures, "Identity accounts and project memberships remain identical");
                using var read = open();
                var projects = await read.Projects.AsNoTracking().Where(p => p.Id == firstId || p.Id == secondId).ToListAsync();
                Check(projects.Count == 2 && projects.All(p => p.Code == "WF" && p.TaskCodePrefix == "WF" && p.IsDefault), "two owners retain separate default projects sharing WF");
                Check((await read.Projects.AsNoTracking().SingleAsync(p => p.Id == renamedId)).Code == renamedCode, "an explicitly renamed default project keeps its chosen code");
                Check(!await read.Projects.AnyAsync(p => p.Code == "WF" && (!p.IsDefault || p.OwnerId == null)), "WF code belongs only to owned default projects");
                Check(!await read.Projects.AnyAsync(p => p.IsDefault && p.OwnerId != null && p.Code.StartsWith("WFDEFAULT")), "generated legacy default codes are converted");
                Check((await read.Database.GetAppliedMigrationsAsync()).Last() == "20261130084536_UseShortDefaultProjectCodes", "expected project code migration is applied before collaboration migration");
            }
            finally
            {
                using var cleanup = open();
                await cleanup.Tasks.Where(t => (t.OwnerId == a.UserId || t.OwnerId == b.UserId) && t.Title == marker).ExecuteDeleteAsync();
            }
        }
        Check(await Scalar(taskSnapshot) == tasksBefore, "owned migration task fixtures are cleaned and original tasks survive");
        Check(await Scalar(projectSnapshot) == projectsBefore, "owned migration project fixtures are cleaned and original project metadata survives");
        Check(await Scalar(usersSnapshot) == usersBefore && await Scalar(membersSnapshot) == membersBefore, "owned account fixtures are cleaned and original accounts and memberships survive");
        Console.WriteLine($"{count} isolated project code migration preservation checks passed. No live migration was attempted.");
    }

    private static async Task PrepareCollaborationMigration(NpgsqlConnectionStringBuilder connection, Func<WorkFlowDbContext> open)
    {
        using (var current = open())
        {
            var pending = (await current.Database.GetPendingMigrationsAsync()).ToArray();
            if (pending.Length == 0)
            {
                Console.WriteLine("PASS: No pending collaboration migration; existing isolated schema retained without fixture writes.");
                return;
            }
            if (!pending.SequenceEqual([CollaborationMigration, WorkspaceMigration, .. FeatureMigrations])
                || (await current.Database.GetAppliedMigrationsAsync()).LastOrDefault() != "20261130084536_UseShortDefaultProjectCodes")
                throw new InvalidOperationException("Unexpected isolated migration path; refusing collaboration fixture writes.");
        }
        var count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Collaboration migration " + label);
            count++;
            Console.WriteLine("PASS: Collaboration migration " + label);
        }
        await using var raw = new NpgsqlConnection(connection.ConnectionString);
        await raw.OpenAsync();
        async Task<string> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, raw);
            return (await command.ExecuteScalarAsync())?.ToString() ?? "";
        }
        const string tasksSql = "SELECT COALESCE(jsonb_agg(to_jsonb(t)-'Version'-'Kind' ORDER BY \"Id\"),'[]')::text FROM \"Tasks\" t";
        const string projectsSql = "SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY \"Id\"),'[]')::text FROM \"Projects\" p";
        const string usersSql = "SELECT COALESCE(jsonb_agg(to_jsonb(u) ORDER BY \"Id\"),'[]')::text FROM \"AspNetUsers\" u";
        const string sequenceSql = "SELECT last_value::text||':'||is_called::text FROM \"TaskCodeSequence\"";
        var tasksOriginal = await Scalar(tasksSql);
        var projectsOriginal = await Scalar(projectsSql);
        var usersOriginal = await Scalar(usersSql);
        await using (var owner = await TestAccount.Create(open))
        await using (var viewer = await TestAccount.Create(open))
        {
            var marker = "COLLAB-MIGRATION-" + Guid.NewGuid().ToString("N");
            var projectId = Guid.NewGuid();
            var missingOwnerProjectId = Guid.NewGuid();
            var prefix = "M" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            using (var setup = open())
            {
                setup.Projects.Add(new WorkFlow.Mvc.Models.Project(marker)
                { Id = projectId, OwnerId = owner.UserId, Code = prefix, TaskCodePrefix = prefix });
                setup.Projects.Add(new WorkFlow.Mvc.Models.Project(marker + " missing owner membership")
                { Id = missingOwnerProjectId, OwnerId = owner.UserId, Code = prefix + "B", TaskCodePrefix = prefix + "B" });
                setup.ProjectMembers.Add(new WorkFlow.Mvc.Models.ProjectMember
                { ProjectId = projectId, UserId = viewer.UserId, Role = WorkFlow.Mvc.Models.ProjectRole.Viewer });
                setup.ProjectMembers.Add(new WorkFlow.Mvc.Models.ProjectMember
                { ProjectId = projectId, UserId = owner.UserId, Role = WorkFlow.Mvc.Models.ProjectRole.Member });
                var task = new WorkFlow.Mvc.Models.TaskItem(marker + " owned", "Legacy content", WorkFlow.Mvc.Enums.Priority.Critical, WorkFlow.Mvc.Enums.Status.InProgress)
                { ProjectId = projectId, DueDate = WorkFlow.Mvc.Services.TaskDates.ToUtc(new DateOnly(2028, 2, 29)) };
                task.AssignOwner(owner.UserId);
                task.AssignProjectCode(1, prefix);
                var historical = new WorkFlow.Mvc.Models.TaskItem(marker + " unowned", "Historical task", WorkFlow.Mvc.Enums.Priority.Low, WorkFlow.Mvc.Enums.Status.Todo)
                { ProjectId = projectId };
                historical.AssignProjectCode(2, prefix);
                await setup.SaveChangesAsync();
                await InsertTaskWithoutVersion(setup, task);
                await InsertTaskWithoutVersion(setup, historical);
            }
            try
            {
                var tasksBefore = await Scalar(tasksSql);
                var projectsBefore = await Scalar(projectsSql);
                var usersBefore = await Scalar(usersSql);
                var sequenceBefore = await Scalar(sequenceSql);
                using (var migrate = open()) await migrate.Database.MigrateAsync();
                Check(await Scalar(tasksSql) == tasksBefore, "all original task fields, Guid, WF codes, creator, responsibility and timestamps are preserved");
                Check(await Scalar(projectsSql) == projectsBefore, "all project fields and identifiers are preserved");
                Check(await Scalar(usersSql) == usersBefore, "all Identity user fields are preserved");
                Check(await Scalar(sequenceSql) == sequenceBefore, "global WF task sequence is preserved");
                using var read = open();
                Check(await read.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.UserId == owner.UserId && member.Role == WorkFlow.Mvc.Models.ProjectRole.Owner), "legacy owner with Member role is corrected to Owner");
                Check(await read.ProjectMembers.AnyAsync(member => member.ProjectId == missingOwnerProjectId && member.UserId == owner.UserId && member.Role == WorkFlow.Mvc.Models.ProjectRole.Owner), "legacy project owner receives missing Owner membership");
                Check(await read.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.UserId == viewer.UserId && member.Role == WorkFlow.Mvc.Models.ProjectRole.Viewer), "existing nonowner membership keeps its Viewer role");
                Check(!await read.ProjectInvitations.AnyAsync(), "migration creates no fabricated invitations");
                Check(!await read.Projects.AnyAsync(project => project.OwnerId != null && !project.Members.Any(member => member.UserId == project.OwnerId && member.Role == WorkFlow.Mvc.Models.ProjectRole.Owner)), "every existing owned project has its Owner membership");
                Check(!new WorkFlow.Mvc.Services.TaskService(read, viewer).TumGorevleriGetir(marker, projectId: projectId).Any(task => task.OwnerId == null), "historical unowned task is not exposed through shared membership");
                Check(!(await read.Database.GetPendingMigrationsAsync()).Any(), "complete collaboration schema is applied");
            }
            finally
            {
                using var cleanup = open();
                await cleanup.Tasks.Where(task => task.ProjectId == projectId && task.Title.StartsWith(marker)).ExecuteDeleteAsync();
            }
        }
        Check(await Scalar(tasksSql) == tasksOriginal, "owned task fixtures cleaned with every original task preserved");
        Check(await Scalar(projectsSql) == projectsOriginal, "owned project fixtures cleaned with original projects preserved");
        Check(await Scalar(usersSql) == usersOriginal, "owned Identity fixtures cleaned with original users preserved");
        Console.WriteLine($"{count} isolated collaboration migration preservation checks passed. No live migration was attempted.");
    }

    private static async Task InsertTaskWithoutVersion(WorkFlowDbContext db, WorkFlow.Mvc.Models.TaskItem task,
        bool allocateCode = false)
    {
        var code = allocateCode
            ? await db.Database.SqlQueryRaw<long>("SELECT nextval('\"TaskCodeSequence\"') AS \"Value\"").SingleAsync()
            : task.CodeNumber;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Tasks" ("Id","CodeNumber","TaskCodePrefix","ProjectId","OwnerId","AssigneeId",
                                 "Title","Description","Status","Priority","CreatedDate","DueDate")
            VALUES ({task.Id},{code},{task.TaskCodePrefix},{task.ProjectId},{task.OwnerId},{task.AssigneeId},
                    {task.Title},{task.Description},{(int)task.Status},{(int)task.Priority},{task.CreatedDate},{task.DueDate})
            """);
    }

    private static async Task PrepareTaskWorkspaceMigration(Func<WorkFlowDbContext> open)
    {
        using var database = open();
        var pending = (await database.Database.GetPendingMigrationsAsync()).ToArray();
        if (pending.Length == 0)
        {
            Console.WriteLine("PASS: No pending workspace migration; isolated schema retained without fixture writes.");
            return;
        }
        if (!pending.SequenceEqual([WorkspaceMigration, .. FeatureMigrations]) ||
            (await database.Database.GetAppliedMigrationsAsync()).LastOrDefault() != CollaborationMigration)
            throw new InvalidOperationException("Unexpected isolated workspace migration path.");

        const string Snapshot = """
            SELECT jsonb_build_object(
                'tasks',(SELECT jsonb_agg(to_jsonb(t)-'Version'-'Kind' ORDER BY "Id") FROM "Tasks" t),
                'projects',(SELECT jsonb_agg(to_jsonb(p) ORDER BY "Id") FROM "Projects" p),
                'users',(SELECT jsonb_agg(to_jsonb(u) ORDER BY "Id") FROM "AspNetUsers" u),
                'members',(SELECT jsonb_agg(to_jsonb(m) ORDER BY "ProjectId","UserId") FROM "ProjectMembers" m),
                'invitations',(SELECT jsonb_agg(to_jsonb(i) ORDER BY "Id") FROM "ProjectInvitations" i),
                'sequence',(SELECT jsonb_build_array(last_value, is_called) FROM "TaskCodeSequence"))::text AS "Value"
            """;
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Workspace migration " + message);
            count++;
            Console.WriteLine("PASS: Workspace migration " + message);
        }
        var original = await database.Database.SqlQueryRaw<string>(Snapshot).SingleAsync();
        await using (var account = await TestAccount.Create(open))
        {
            var prefix = "WS" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            var project = new WorkFlow.Mvc.Services.ProjectService(database, account)
                .Create("Workspace migration fixture", "", prefix, "#7864D9", "folder");
            var task = new WorkFlow.Mvc.Models.TaskItem("Legacy collaboration task", "Preserve every existing field",
                WorkFlow.Mvc.Enums.Priority.High, WorkFlow.Mvc.Enums.Status.InProgress)
            {
                ProjectId = project.Id,
                AssigneeId = account.UserId,
                DueDate = WorkFlow.Mvc.Services.TaskDates.ToUtc(new DateOnly(2028, 2, 29))
            };
            task.AssignOwner(account.UserId);
            task.AssignProjectCode(1, prefix);
            await InsertTaskWithoutVersion(database, task);
            try
            {
                var before = await database.Database.SqlQueryRaw<string>(Snapshot).SingleAsync();
                await database.GetService<IMigrator>().MigrateAsync(FeatureMigrations.Last());
                using var read = open();
                Check(await read.Database.SqlQueryRaw<string>(Snapshot).SingleAsync() == before,
                    "all original task fields, codes, users, projects, invitations, memberships and sequence preserved");
                Check(await read.Tasks.Where(item => item.Id == task.Id).Select(item => item.Version).SingleAsync() == Guid.Empty,
                    "legacy task has neutral concurrency token");
                Check(!await read.TaskComments.AnyAsync() && !await read.TaskActivities.AnyAsync() &&
                    !await read.TaskFollowers.AnyAsync() && !await read.TaskAttachments.AnyAsync() && !await read.TaskNotifications.AnyAsync(),
                    "no historical workspace activity or notifications fabricated");
                Check(!(await read.Database.GetPendingMigrationsAsync()).Any(), "schema is current");
            }
            finally
            {
                using var cleanup = open();
                await cleanup.Tasks.Where(item => item.Id == task.Id).ExecuteDeleteAsync();
            }
        }
        Check(await database.Database.SqlQueryRaw<string>(Snapshot).SingleAsync() == original,
            "owned migration fixture removed with isolated baseline preserved");
        Console.WriteLine($"{count} isolated workspace migration preservation checks passed.");
    }

    private static async Task PrepareFeatureMigrations(NpgsqlConnectionStringBuilder connection, Func<WorkFlowDbContext> open)
    {
        using var database = open();
        var pending = (await database.Database.GetPendingMigrationsAsync()).ToArray();
        if (pending.Length == 0)
        {
            Console.WriteLine("PASS: Feature schema current; no migration writes.");
            return;
        }
        var applied = (await database.Database.GetAppliedMigrationsAsync()).ToArray();
        if (!pending.SequenceEqual(FeatureMigrations.Where(migration => !applied.Contains(migration))) ||
            !applied.Contains(WorkspaceMigration))
            throw new InvalidOperationException("Unexpected isolated feature migration path.");
        await using var raw = new NpgsqlConnection(connection.ConnectionString);
        await raw.OpenAsync();
        async Task<string> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, raw);
            return (await command.ExecuteScalarAsync())?.ToString() ?? "";
        }
        var tableNames = new List<string>();
        await using (var command = new NpgsqlCommand("SELECT tablename FROM pg_tables WHERE schemaname='public' AND tablename <> '__EFMigrationsHistory' ORDER BY tablename", raw))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tableNames.Add(reader.GetString(0));
        async Task<Dictionary<string, string>> Snapshot()
        {
            var values = new Dictionary<string, string>();
            foreach (var table in tableNames)
            {
                var row = table == "Tasks" ? "to_jsonb(t)-'Kind'" : "to_jsonb(t)";
                var identifier = table.Replace("\"", "\"\"");
                values[table] = await Scalar($"SELECT COALESCE(jsonb_agg({row} ORDER BY ({row})::text),'[]'::jsonb)::text FROM \"{identifier}\" t");
            }
            values["sequence"] = await Scalar("SELECT last_value::text || ':' || is_called::text FROM \"TaskCodeSequence\"");
            return values;
        }
        var before = await Snapshot();
        await database.GetService<IMigrator>().MigrateAsync(FeatureMigrations.Last());
        var after = await Snapshot();
        if (before.Any(pair => after[pair.Key] != pair.Value))
            throw new InvalidOperationException("Feature migration changed existing isolated data.");
        if (!tableNames.Contains("Subtasks") && await Scalar("SELECT count(*) FROM \"Subtasks\"") != "0")
            throw new InvalidOperationException("Feature migration fabricated historical subtasks.");
        if (!applied.Contains(FeatureMigrations.Last()) && await Scalar("SELECT count(*) FROM \"Tasks\" WHERE \"Kind\" <> 0") != "0")
            throw new InvalidOperationException("Legacy task kinds were not initialized compatibly.");
        if ((await database.Database.GetPendingMigrationsAsync()).Any())
            throw new InvalidOperationException("Feature migration left pending schema changes.");
        Console.WriteLine("PASS: Feature migrations preserve all existing tables and sequence; legacy task kinds default to Task and no subtasks fabricated.");
    }
}
