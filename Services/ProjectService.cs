using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Services;

public class ProjectService(WorkFlowDbContext db, ICurrentUser currentUser) : IProjectService
{
    private readonly ProjectAuthorization authorization = new(db, currentUser);
    private IQueryable<Project> OwnedProjects() => authorization.AccessibleProjects();

    public List<Project> GetProjects()
    {
        var projects = OwnedProjects().AsNoTracking().OrderBy(project => project.IsArchived)
            .ThenByDescending(project => project.IsDefault).ThenBy(project => project.Name).ThenBy(project => project.Id).ToList();
        authorization.PopulatePermissions(projects);
        return projects;
    }

    public Project? GetProject(Guid id)
    {
        var project = OwnedProjects().AsNoTracking().SingleOrDefault(project => project.Id == id);
        if (project is not null) authorization.Permissions(project);
        return project;
    }

    public Project Create(string name, string? description, string code, string color, string icon)
        => Create(Guid.NewGuid(), name, description, code, color, icon);

    internal Project Create(Guid id, string name, string? description, string code, string color, string icon)
    {
        var userId = RequireUser();
        Validate(name, description, code, color, icon);
        code = code.Trim().ToUpperInvariant();
        CheckReservedCode(code);
        using var transaction = db.Database.BeginTransaction();
        LockCodes();
        CheckCode(code);
        var project = new Project(name.Trim())
        {
            Id = id,
            OwnerId = userId, Description = description?.Trim() ?? string.Empty,
            Code = code, TaskCodePrefix = code, Color = color.ToUpperInvariant(), Icon = icon
        };
        project.Members.Add(new ProjectMember { ProjectId = project.Id, UserId = userId, Role = ProjectRole.Owner });
        db.Projects.Add(project);
        Save();
        transaction.Commit();
        return project;
    }

    public bool Update(Guid id, string name, string? description, string code, string color, string icon)
    {
        Validate(name, description, code, color, icon);
        using var transaction = db.Database.BeginTransaction();
        LockCodes();
        var project = LockOwned(id);
        if (project is null || !project.Permissions.CanManageProject) return false;
        code = code.Trim().ToUpperInvariant();
        if (code == "WF")
        {
            if (!project.IsDefault || project.OwnerId is null)
                throw new GecersizGorevException("WF kodu yalnız varsayılan proje için kullanılabilir.");
        }
        else
        {
            if (code != project.Code) CheckReservedCode(code);
            CheckCode(code, id);
        }
        project.Name = name.Trim();
        project.Description = description?.Trim() ?? string.Empty;
        project.Code = code;
        project.Color = color.ToUpperInvariant();
        project.Icon = icon;
        Save();
        transaction.Commit();
        return true;
    }

    public bool SetArchived(Guid id, bool archived)
    {
        using var transaction = db.Database.BeginTransaction();
        var project = LockOwned(id);
        if (project is null || !project.Permissions.CanArchiveProject) return false;
        project.IsArchived = archived;
        db.SaveChanges();
        transaction.Commit();
        return true;
    }

    public Project GetOrCreateDefault()
    {
        var userId = RequireUser();
        using var transaction = db.Database.BeginTransaction();
        // Aynı kullanıcı için ilk projeyi eşzamanlı oluşturan istekler sırayla ilerler.
        db.Database.ExecuteSqlInterpolated($"SELECT pg_advisory_xact_lock(hashtextextended({userId}, 0))");
        var project = db.Projects.SingleOrDefault(item => item.IsDefault && item.OwnerId == userId);
        if (project is null)
        {
            project = new Project("Görevlerim")
            {
                OwnerId = userId, IsDefault = true, Code = "WF", TaskCodePrefix = "WF"
            };
            project.Members.Add(new ProjectMember { ProjectId = project.Id, UserId = userId, Role = ProjectRole.Owner });
            db.Projects.Add(project);
            db.SaveChanges();
        }
        transaction.Commit();
        return project;
    }

    private Project? LockOwned(Guid id)
    {
        RequireUser();
        return authorization.Lock(id);
    }

    private string RequireUser() => string.IsNullOrWhiteSpace(currentUser.UserId)
        ? throw new UnauthorizedAccessException("Oturum açmanız gerekiyor.") : currentUser.UserId;

    private static void Validate(string name, string? description, string code, string color, string icon)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120 || description?.Length > 1000)
            throw new GecersizGorevException("Proje adı ve açıklamasını kontrol edin.");
        if (string.IsNullOrWhiteSpace(code) || !Regex.IsMatch(code.Trim().ToUpperInvariant(), "^[A-Z][A-Z0-9]{1,31}$") ||
            code.Trim().Equals("WFLEGACY", StringComparison.OrdinalIgnoreCase))
            throw new GecersizGorevException("Proje kodu 2–32 harf veya rakam içermeli ve harfle başlamalıdır.");
        if (color is null || !Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$") ||
            icon is not ("folder" or "briefcase" or "code" or "star" or "rocket" or "book" or "users" or "chart" or "globe" or "heart" or "lightbulb" or "shield"))
            throw new GecersizGorevException("Geçerli bir proje rengi ve simgesi seçin.");
    }

    private void CheckCode(string code, Guid? except = null)
    {
        if (db.Projects.Any(project => project.Id != except && (project.Code == code || project.TaskCodePrefix == code)))
            throw new GecersizGorevException("Bu proje kodu kullanılıyor. Başka bir kod seçin.");
    }

    private void LockCodes() => db.Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(198245117, 1)");

    private static void CheckReservedCode(string code)
    {
        if (code.StartsWith("WFDEFAULT", StringComparison.Ordinal) || code is "WF" or "WFLEGACY")
            throw new GecersizGorevException("Bu proje kodu sistem tarafından ayrılmıştır.");
    }

    private void Save()
    {
        try { db.SaveChanges(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new GecersizGorevException("Bu proje kodu kullanılıyor. Başka bir kod seçin.");
        }
    }
}
