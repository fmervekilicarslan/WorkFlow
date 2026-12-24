using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Services;

public class TaskService : ITaskService
{
    private readonly WorkFlowDbContext _dbContext;
    private readonly ICurrentUser? _currentUser;

    public TaskService(WorkFlowDbContext dbContext, ICurrentUser? currentUser = null)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
    }

    private IQueryable<TaskItem> OwnedTasks(bool tracking = false, Guid? projectId = null, bool includeArchived = false)
    {
        var accessible = new ProjectAuthorization(_dbContext, _currentUser).AccessibleTasks();
        var query = tracking ? accessible : accessible.AsNoTracking();
        return query.Include(task => task.Project)
            .Where(task => projectId.HasValue ? task.ProjectId == projectId.Value : includeArchived || !task.Project!.IsArchived);
    }

    public void GorevEkle(TaskItem yeniGorev, Guid? projectId = null)
    {
        AlanlariDogrula(yeniGorev.Title, yeniGorev.Description, yeniGorev.Priority, yeniGorev.Status, yeniGorev.DueDate);
        if (!Enum.IsDefined(yeniGorev.Kind)) throw new GecersizGorevException("Geçerli bir görev türü seçin.");
        var userId = _currentUser?.UserId;
        if (string.IsNullOrWhiteSpace(userId)) throw new UnauthorizedAccessException("Oturum açmanız gerekiyor.");
        var projectService = new ProjectService(_dbContext, _currentUser!);
        var project = projectId.HasValue ? projectService.GetProject(projectId.Value) : projectService.GetOrCreateDefault();
        if (project is null) throw new GecersizGorevException("Proje bulunamadı.");
        using var transaction = _dbContext.Database.BeginTransaction();
        project = LockProject(project.Id, "create");
        if (yeniGorev.AssigneeId is not null && !project.Permissions.CanAssignTask)
            throw new GecersizGorevException("Görev atama yetkiniz bulunmuyor.");
        new ProjectAuthorization(_dbContext, _currentUser).ValidateAssignee(project.Id, yeniGorev.AssigneeId);
        yeniGorev.AssignOwner(userId);
        yeniGorev.ProjectId = project.Id;
        yeniGorev.Project = project;
        yeniGorev.TaskCodePrefix = project.TaskCodePrefix;
        if (!project.IsDefault)
        {
            yeniGorev.AssignProjectCode(project.NextTaskNumber, project.TaskCodePrefix);
            project.NextTaskNumber = checked(project.NextTaskNumber + 1);
        }
        yeniGorev.Title = yeniGorev.Title.Trim();
        yeniGorev.Description = yeniGorev.Description?.Trim() ?? string.Empty;
        _dbContext.Tasks.Add(yeniGorev);
        TaskAudit.Created(_dbContext, yeniGorev, userId);
        _dbContext.SaveChanges();
        transaction.Commit();
    }

    private Project LockProject(Guid projectId, string operation = "edit")
    {
        var project = new ProjectAuthorization(_dbContext, _currentUser).Lock(projectId);
        if (project is null) throw new GecersizGorevException("Proje bulunamadı.");
        var allowed = operation switch
        {
            "create" => project.Permissions.CanCreateTask,
            "delete" => project.Permissions.CanDeleteTask,
            "assign" => project.Permissions.CanAssignTask,
            _ => project.Permissions.CanEditTask
        };
        if (!allowed) throw new GecersizGorevException("Bu görev işlemi için yetkiniz bulunmuyor.");
        return project;
    }

    internal static void AlanlariDogrula(string title, string? description, Priority priority, Status status, DateTime? dueDate)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new GecersizGorevException("Görev başlığı boş olamaz!");
        }

        if (title.Length > 120 || description?.Length > 1000 ||
            !Enum.IsDefined(priority) || !Enum.IsDefined(status))
            throw new GecersizGorevException("Görev alanlarını kontrol edin.");
        if (dueDate.HasValue && dueDate.Value.Kind != DateTimeKind.Utc)
            throw new GecersizGorevException("Son teslim tarihi UTC olmalıdır.");

        if (dueDate.HasValue && TaskDates.LocalDate(dueDate.Value).Year is < 1900 or > 9998)
            throw new GecersizGorevException("1900 ile 9998 yılları arasında bir tarih seçin.");
    }

    public TaskItem? GorevGetir(Guid id)
    {
        var task = OwnedTasks(includeArchived: true).SingleOrDefault(task => task.Id == id);
        if (task?.Project is not null) new ProjectAuthorization(_dbContext, _currentUser).Permissions(task.Project);
        if (task is not null) WithDisplayUsers([task]);
        return task;
    }

    public bool GorevGuncelle(Guid id, string title, string? description, Priority priority, Status status, DateTime? dueDate)
        => UpdateTask(id, title, description, priority, status, dueDate, null, false);

    public bool GorevGuncelleAtamayla(Guid id, string title, string? description, Priority priority, Status status, DateTime? dueDate, string? assigneeId)
        => UpdateTask(id, title, description, priority, status, dueDate, assigneeId, true);

    public bool GorevGuncelleAtamayla(Guid id, string title, string? description, Priority priority, Status status,
        DateTime? dueDate, string? assigneeId, Guid? version)
        => UpdateTask(id, title, description, priority, status, dueDate, assigneeId, true, version);

    public bool GorevGuncelleAtamayla(Guid id, string title, string? description, Priority priority, Status status,
        DateTime? dueDate, string? assigneeId, Guid? version, TaskKind kind)
        => UpdateTask(id, title, description, priority, status, dueDate, assigneeId, true, version, kind);

    private bool UpdateTask(Guid id, string title, string? description, Priority priority, Status status,
        DateTime? dueDate, string? assigneeId, bool updateAssignment, Guid? version = null, TaskKind? kind = null)
    {
        AlanlariDogrula(title, description, priority, status, dueDate);
        if (kind.HasValue && !Enum.IsDefined(kind.Value)) throw new GecersizGorevException("Geçerli bir görev türü seçin.");
        using var transaction = _dbContext.Database.BeginTransaction();
        var task = OwnedTasks(true, includeArchived: true).SingleOrDefault(task => task.Id == id);
        if (task is null) return false;
        var project = LockProject(task.ProjectId);
        _dbContext.Entry(task).Reload();
        if (_dbContext.Entry(task).State == EntityState.Detached) return false;
        if (version.HasValue && task.Version != version.Value)
            throw new GecersizGorevException("Görev başka bir işlemle değişti. Sayfayı yenileyip tekrar deneyin.");
        var before = TaskAudit.Values.From(task);
        if (updateAssignment)
        {
            if (task.AssigneeId != assigneeId && !project.Permissions.CanAssignTask)
                throw new GecersizGorevException("Görev atama yetkiniz bulunmuyor.");
            new ProjectAuthorization(_dbContext, _currentUser).ValidateAssignee(task.ProjectId, assigneeId);
            task.AssigneeId = string.IsNullOrEmpty(assigneeId) ? null : assigneeId;
        }
        task.Title = title.Trim();
        task.Description = description?.Trim() ?? string.Empty;
        task.Priority = priority;
        task.Status = status;
        if (kind.HasValue) task.Kind = kind.Value;
        task.DueDate = dueDate;
        TaskAudit.Changed(_dbContext, task, _currentUser!.UserId!, before);
        try { _dbContext.SaveChanges(); transaction.Commit(); }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }

    public TaskPage SayfaliGorevleriGetir(string? search = null, Status? status = null, Priority? priority = null,
        TaskSort sort = TaskSort.Newest, int page = 1, int pageSize = 10, Guid? projectId = null, string? assigneeId = null, string? scope = null)
    {
        if (page < 1 || pageSize is < 5 or > 50 || !Enum.IsDefined(sort) ||
            (status.HasValue && !Enum.IsDefined(status.Value)) || (priority.HasValue && !Enum.IsDefined(priority.Value)))
            throw new GecersizGorevException("Listeleme seçeneklerini kontrol edin.");
        var query = ListeSorgusu(search, status, priority, projectId, assigneeId, scope);
        var count = query.Count();
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)));
        IOrderedQueryable<TaskItem> ordered = sort switch
        {
            TaskSort.Oldest => query.OrderBy(t => t.CreatedDate).ThenBy(t => t.Id),
            TaskSort.PriorityHigh => query.OrderByDescending(t => t.Priority == Priority.Critical ? 3 : t.Priority == Priority.High ? 2 : t.Priority == Priority.Normal ? 1 : 0).ThenByDescending(t => t.CreatedDate).ThenBy(t => t.Id),
            TaskSort.PriorityLow => query.OrderBy(t => t.Priority == Priority.Critical ? 3 : t.Priority == Priority.High ? 2 : t.Priority == Priority.Normal ? 1 : 0).ThenByDescending(t => t.CreatedDate).ThenBy(t => t.Id),
            TaskSort.DueSoon => query.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenByDescending(t => t.CreatedDate).ThenBy(t => t.Id),
            TaskSort.DueLatest => query.OrderBy(t => t.DueDate == null).ThenByDescending(t => t.DueDate).ThenByDescending(t => t.CreatedDate).ThenBy(t => t.Id),
            _ => query.OrderByDescending(t => t.CreatedDate).ThenBy(t => t.Id)
        };
        return new TaskPage { Items = WithPermissions(ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList()),
            TotalCount = count, Page = page, PageSize = pageSize };
    }

    public void GorevSil(Guid gorevId)
    {
        using var transaction = _dbContext.Database.BeginTransaction();
        TaskItem? gorev = OwnedTasks(true, includeArchived: true).SingleOrDefault(task => task.Id == gorevId);
        if (gorev is null)
        {
            throw new GecersizGorevException("Silinecek görev bulunamadı.");
        }

        LockProject(gorev.ProjectId, "delete");
        _dbContext.Entry(gorev).Reload();
        if (_dbContext.Entry(gorev).State == EntityState.Detached)
            throw new GecersizGorevException("Silinecek görev bulunamadı.");
        _dbContext.Tasks.Remove(gorev);
        _dbContext.SaveChanges();
        transaction.Commit();
    }

    public void GorevDurumunuGuncelle(Guid gorevId, Status yeniDurum)
    {
        if (!Enum.IsDefined(yeniDurum))
        {
            throw new GecersizGorevException("Geçersiz görev durumu.");
        }

        using var transaction = _dbContext.Database.BeginTransaction();
        TaskItem? gorev = OwnedTasks(true, includeArchived: true).SingleOrDefault(task => task.Id == gorevId);
        if (gorev is null)
        {
            throw new GecersizGorevException("Güncellenecek görev bulunamadı.");
        }

        LockProject(gorev.ProjectId);
        _dbContext.Entry(gorev).Reload();
        if (_dbContext.Entry(gorev).State == EntityState.Detached)
            throw new GecersizGorevException("Güncellenecek görev bulunamadı.");
        var before = TaskAudit.Values.From(gorev);
        gorev.Status = yeniDurum;
        TaskAudit.Changed(_dbContext, gorev, _currentUser!.UserId!, before);
        _dbContext.SaveChanges();
        transaction.Commit();
    }

    public List<TaskItem> TumGorevleriGetir(string? search = null, Status? status = null, Priority? priority = null, Guid? projectId = null, string? assigneeId = null, string? scope = null)
    {
        return WithPermissions(ListeSorgusu(search, status, priority, projectId, assigneeId, scope).ToList());
    }

    public IQueryable<TaskItem> ListeSorgusu(string? search = null, Status? status = null, Priority? priority = null, Guid? projectId = null, string? assigneeId = null, string? scope = null)
    {
        var query = OwnedTasks(projectId: projectId, includeArchived: scope is "assigned" or "created" or "all");
        if (!string.IsNullOrWhiteSpace(assigneeId)) query = assigneeId == "unassigned"
            ? query.Where(task => task.AssigneeId == null) : query.Where(task => task.AssigneeId == assigneeId);
        if (scope == "assigned") query = query.Where(task => task.AssigneeId == _currentUser!.UserId);
        if (scope == "created") query = query.Where(task => task.OwnerId == _currentUser!.UserId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var codeNumber = 0L;
            var separator = term.LastIndexOf('-');
            var codePrefix = separator > 0 ? term[..separator].ToUpperInvariant() : string.Empty;
            var isCodeSearch = separator > 0 &&
                long.TryParse(term.AsSpan(separator + 1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out codeNumber) && codeNumber > 0;
            var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(task => EF.Functions.ILike(task.Title, pattern, "\\") ||
                EF.Functions.ILike(task.Description, pattern, "\\") ||
                (isCodeSearch && task.CodeNumber == codeNumber && task.TaskCodePrefix == codePrefix));
        }
        if (status.HasValue) query = query.Where(task => task.Status == status.Value);
        if (priority.HasValue) query = query.Where(task => task.Priority == priority.Value);
        return query.OrderByDescending(gorev => gorev.CreatedDate)
            .ThenBy(gorev => gorev.Id);
    }

    public List<TaskItem> TakvimGorevleriniGetir(DateTime startUtc, DateTime endUtc,
        string? search = null, Status? status = null, Priority? priority = null, Guid? projectId = null)
    {
        TakvimFiltreleriniDogrula(search, status, priority);
        if (startUtc.Kind != DateTimeKind.Utc || endUtc.Kind != DateTimeKind.Utc || startUtc >= endUtc)
            throw new GecersizGorevException("Geçerli bir UTC tarih aralığı seçin.");

        return WithPermissions(ListeSorgusu(search, status, priority, projectId)
            .Where(task => task.DueDate.HasValue && task.DueDate.Value >= startUtc && task.DueDate.Value < endUtc)
            .OrderBy(task => task.DueDate).ThenBy(task => task.CreatedDate).ThenBy(task => task.Id)
            .ToList());
    }

    public TaskPage TarihsizGorevleriGetir(string? search = null, Status? status = null, Priority? priority = null,
        int page = 1, int pageSize = 10, Guid? projectId = null)
    {
        TakvimFiltreleriniDogrula(search, status, priority);
        if (page < 1 || pageSize is < 5 or > 50)
            throw new GecersizGorevException("Tarihsiz görev sayfalama seçeneklerini kontrol edin.");

        var query = ListeSorgusu(search, status, priority, projectId).Where(task => task.DueDate == null);
        var count = query.Count();
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)));
        return new TaskPage
        {
            Items = WithPermissions(query.Skip((page - 1) * pageSize).Take(pageSize).ToList()),
            TotalCount = count, Page = page, PageSize = pageSize
        };
    }

    public bool Assign(Guid id, string? assigneeId)
    {
        using var transaction = _dbContext.Database.BeginTransaction();
        var task = OwnedTasks(true, includeArchived: true).SingleOrDefault(task => task.Id == id);
        if (task is null) return false;
        LockProject(task.ProjectId, "assign");
        _dbContext.Entry(task).Reload();
        if (_dbContext.Entry(task).State == EntityState.Detached) return false;
        var before = TaskAudit.Values.From(task);
        new ProjectAuthorization(_dbContext, _currentUser).ValidateAssignee(task.ProjectId, assigneeId);
        task.AssigneeId = string.IsNullOrEmpty(assigneeId) ? null : assigneeId;
        TaskAudit.Changed(_dbContext, task, _currentUser!.UserId!, before);
        _dbContext.SaveChanges();
        transaction.Commit();
        return true;
    }

    private List<TaskItem> WithPermissions(List<TaskItem> tasks)
    {
        var authorization = new ProjectAuthorization(_dbContext, _currentUser);
        var projects = tasks.Select(task => task.Project).OfType<Project>().DistinctBy(project => project.Id).ToList();
        authorization.PopulatePermissions(projects);
        var permissions = projects.ToDictionary(project => project.Id, project => project.Permissions);
        foreach (var task in tasks)
            if (task.Project is not null) task.Project.Permissions = permissions[task.ProjectId];
        WithDisplayUsers(tasks);
        return tasks;
    }

    private void WithDisplayUsers(List<TaskItem> tasks)
    {
        var ids = tasks.SelectMany(task => new[] { task.AssigneeId, task.OwnerId }).OfType<string>().Distinct().ToArray();
        var users = _dbContext.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .Select(user => new ApplicationUser { Id = user.Id, DisplayName = user.DisplayName, UserName = user.UserName, PhotoKey = user.PhotoKey })
            .ToDictionary(user => user.Id);
        foreach (var task in tasks)
        {
            task.Assignee = task.AssigneeId is not null ? users.GetValueOrDefault(task.AssigneeId) : null;
            task.Creator = task.OwnerId is not null ? users.GetValueOrDefault(task.OwnerId) : null;
        }
    }

    private static void TakvimFiltreleriniDogrula(string? search, Status? status, Priority? priority)
    {
        if (search?.Length > 200 || (status.HasValue && !Enum.IsDefined(status.Value)) ||
            (priority.HasValue && !Enum.IsDefined(priority.Value)))
            throw new GecersizGorevException("Takvim filtrelerini kontrol edin.");
    }

    public TaskSummary OzetGetir(Guid? projectId = null, string? scope = null) =>
        ListeSorgusu(projectId: projectId, scope: scope).GroupBy(task => 1)
        .Select(group => new TaskSummary
        {
            Total = group.Count(),
            Todo = group.Count(task => task.Status == Status.Todo),
            InProgress = group.Count(task => task.Status == Status.InProgress),
            Completed = group.Count(task => task.Status == Status.Completed)
        }).SingleOrDefault() ?? new TaskSummary();
}
