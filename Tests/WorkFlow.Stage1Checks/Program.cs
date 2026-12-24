using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;
using WorkFlow.Mvc.ViewModels;

if (args.Length > 0)
{
    try
    {
        if (args.Length != 1) throw new InvalidOperationException("Exactly one test mode is required.");
        switch (args[0])
        {
            case "--stage2": await Stage2Checks.Run(); break;
            case "--calendar-focused": await CalendarFocusedChecks.Run(); break;
            case "--collaboration-focused": await CollaborationChecks.RunFocused(); break;
            case "--workspace-focused": await WorkspaceChecks.RunFocused(); break;
            case "--team-notifications-focused": await TeamNotificationChecks.RunFocused(); break;
            case "--features-focused":
                var featureConnection = await TestDatabase.VerifiedConnection();
                WorkFlowDbContext OpenFeatures() => new(new DbContextOptionsBuilder<WorkFlowDbContext>()
                    .UseNpgsql(featureConnection.ConnectionString).Options);
                using (var database = OpenFeatures())
                    if ((await database.Database.GetPendingMigrationsAsync()).Any())
                        throw new InvalidOperationException("Feature checks require the migrated isolated database.");
                await using (var host = await TestAuthHost.Start(featureConnection.ConnectionString))
                    Console.WriteLine($"{await SubtaskChecks.Run(host, OpenFeatures) + await ProjectReportChecks.Run(host, OpenFeatures)} feature checks passed.");
                break;
            case "--authentication":
                var authenticationConnection = await TestDatabase.VerifiedConnection();
                WorkFlowDbContext OpenAuthenticationDatabase() => new(new DbContextOptionsBuilder<WorkFlowDbContext>()
                    .UseNpgsql(authenticationConnection.ConnectionString).Options);
                using (var authenticationDatabase = OpenAuthenticationDatabase())
                    if ((await authenticationDatabase.Database.GetPendingMigrationsAsync()).Any())
                        throw new InvalidOperationException("Authentication checks require the existing test schema; migrations are not applied.");
                await using (var authenticationHost = await TestAuthHost.Start(authenticationConnection.ConnectionString))
                {
                    var authenticationCount = await AuthenticationChecks.Run(authenticationHost, OpenAuthenticationDatabase);
                    Console.WriteLine($"{authenticationCount} authentication checks passed.");
                }
                break;
            case "--database": await DatabaseChecks.Run(); break;
            case "--prepare-test-database": await TestDatabase.Prepare(); break;
            default: throw new InvalidOperationException("Unknown test mode; refusing to run.");
        }
    }
    catch (Exception ex)
    {
        // Do not expose connection details from provider exceptions.
        if (ex is Npgsql.PostgresException databaseError)
        {
            var frame = new System.Diagnostics.StackTrace(ex, true).GetFrames()
                .FirstOrDefault(item => item.GetMethod()?.DeclaringType?.Assembly == typeof(TestDatabase).Assembly);
            Console.Error.WriteLine($"PostgreSQL {databaseError.SqlState} at {frame?.GetMethod()?.Name}:{frame?.GetFileLineNumber()}; connection details suppressed.");
        }
        else Console.Error.WriteLine(ex is InvalidOperationException ? ex.Message :
            $"Test run failed ({ex.GetType().Name}); connection details suppressed.");
        Environment.ExitCode = 1;
    }
    return;
}

var checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
    checks++;
    Console.WriteLine($"PASS: {message}");
}
Check((int)Priority.High == 0 && (int)Priority.Normal == 1 && (int)Priority.Low == 2 && (int)Priority.Critical == 3, "Stored priority numbers stay compatible");
var today = new DateOnly(2026, 11, 9);
var utc = TaskDates.ToUtc(today);
Check(utc == new DateTime(2026, 11, 8, 21, 0, 0, DateTimeKind.Utc) && utc.Kind == DateTimeKind.Utc, "Istanbul date converts to UTC");
Check(TaskDates.LocalDate(utc) == today, "Date round trip");
Check(TaskDates.IsOverdue(TaskDates.ToUtc(today.AddDays(-1)), Status.Todo, today), "Yesterday is overdue");
Check(!TaskDates.IsOverdue(utc, Status.InProgress, today), "Due today remains valid for the whole local day");
Check(!TaskDates.IsOverdue(TaskDates.ToUtc(today.AddDays(-1)), Status.Completed, today), "Completed task is never overdue");
Check(TaskDates.IsUpcoming(utc, Status.Todo, today) && TaskDates.IsUpcoming(TaskDates.ToUtc(today.AddDays(7)), Status.Todo, today), "Upcoming includes today and day seven");
Check(!TaskDates.IsUpcoming(TaskDates.ToUtc(today.AddDays(8)), Status.Todo, today) && !TaskDates.IsUpcoming(utc, Status.Completed, today), "Upcoming excludes day eight and completed tasks");
Check(!TaskDates.IsOverdue(null, Status.Todo, today) && !TaskDates.IsUpcoming(null, Status.Todo, today), "Missing date has no deadline badge");
Check(TaskDates.LocalDate(new DateTime(2026, 11, 8, 21, 0, 0, DateTimeKind.Utc)) == today, "Local day changes at Istanbul midnight");
bool Valid(object model) => Validator.TryValidateObject(model, new ValidationContext(model), new List<ValidationResult>(), true);
Check(Valid(new TaskCreateViewModel { Title = "Valid", DueDate = today, Priority = Priority.Critical }), "Critical and selected date pass form validation");
Check(Valid(new TaskCreateViewModel { Title = "Valid" }), "DueDate is optional");
Check(!Valid(new TaskCreateViewModel { Title = " ", Priority = (Priority)999 }), "Blank title and invalid priority rejected");
Check(!Valid(new TaskCreateViewModel { Title = "Valid", DueDate = new DateOnly(1, 1, 1) }), "Unsupported date rejected before timezone conversion");
Check(!Valid(new TaskFilterViewModel { Status = (Status)999 }), "Invalid filter rejected");
using var db = new WorkFlowDbContext(new DbContextOptionsBuilder<WorkFlowDbContext>()
    .UseNpgsql("Host=localhost;Database=not_connected").Options);
var service = new TaskService(db, new TestCurrentUser("qa-offline-owner"));
var sql = service.ListeSorgusu("50%_sale", Status.InProgress, Priority.Critical).ToQueryString();
Check(sql.Contains("ILIKE") && sql.Contains(" OR ") && sql.Contains("Status") && sql.Contains("Priority") && sql.Contains("AND"), "Search and both filters translate together to PostgreSQL");
Check(sql.Contains("ORDER BY") && sql.Contains("CreatedDate\" DESC"), "Newest-first SQL ordering");
Check(sql.Contains("\\%") && sql.Contains("\\_"), "Search wildcard characters escaped");
var entity = db.Model.FindEntityType(typeof(TaskItem))!;
Check(entity.GetIndexes().Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProjectId", "CodeNumber" })), "Task code has a database project-scoped unique index");
Check(entity.FindProperty("CodeNumber")!.GetDefaultValueSql()!.Contains("nextval"), "Code is database sequence generated");
var migrationSql = db.GetService<IMigrator>().GenerateScript("20261104172505_InitialPostgres");
Check(migrationSql.Contains("CREATE SEQUENCE") && migrationSql.Contains("UPDATE \"Tasks\"") && migrationSql.Contains("CREATE UNIQUE INDEX"), "Migration backfills existing tasks and adds uniqueness");
Check(!migrationSql.Contains("DROP TABLE") && !migrationSql.Contains("DELETE FROM"), "Forward migration does not remove existing tasks");
Check(entity.FindProperty("ProjectId") is { IsNullable: false } && entity.GetForeignKeys().Any(f => f.Properties.Any(p => p.Name == "ProjectId")), "Every persisted task requires a project foreign key");
var task = new TaskItem("Title", "Description", Priority.Normal, Status.Todo);
entity.FindProperty("CodeNumber")!.PropertyInfo!.SetValue(task, 1001L);
Check(task.Code == "WF-1001" && task.Id != Guid.Empty, "Code grows beyond three digits while retaining Guid identity");
Console.WriteLine($"{checks} checks passed. Database was not contacted.");
IsolationChecks.Run();
CalendarDateChecks.Run();
CollaborationPolicyChecks.Run();
