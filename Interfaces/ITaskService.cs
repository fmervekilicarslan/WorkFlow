using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Interfaces;

public interface ITaskService
{
    void GorevEkle(TaskItem yeniGorev, Guid? projectId = null);
    void GorevSil(Guid gorevId);
    void GorevDurumunuGuncelle(Guid gorevId, Status yeniDurum);
    List<TaskItem> TumGorevleriGetir(string? search = null, Status? status = null, Priority? priority = null, Guid? projectId = null, string? assigneeId = null, string? scope = null);
    TaskSummary OzetGetir(Guid? projectId = null, string? scope = null);
    TaskItem? GorevGetir(Guid id);
    bool GorevGuncelle(Guid id, string title, string? description, Priority priority, Status status, DateTime? dueDate);
    bool GorevGuncelleAtamayla(Guid id, string title, string? description, Priority priority, Status status, DateTime? dueDate, string? assigneeId);
    bool GorevGuncelleAtamayla(Guid id, string title, string? description, Priority priority, Status status,
        DateTime? dueDate, string? assigneeId, Guid? version) =>
        GorevGuncelleAtamayla(id, title, description, priority, status, dueDate, assigneeId);
    bool GorevGuncelleAtamayla(Guid id, string title, string? description, Priority priority, Status status,
        DateTime? dueDate, string? assigneeId, Guid? version, TaskKind kind) =>
        GorevGuncelleAtamayla(id, title, description, priority, status, dueDate, assigneeId, version);
    bool Assign(Guid id, string? assigneeId);
    TaskPage SayfaliGorevleriGetir(string? search = null, Status? status = null, Priority? priority = null,
        TaskSort sort = TaskSort.Newest, int page = 1, int pageSize = 10, Guid? projectId = null, string? assigneeId = null, string? scope = null);
    List<TaskItem> TakvimGorevleriniGetir(DateTime startUtc, DateTime endUtc,
        string? search = null, Status? status = null, Priority? priority = null, Guid? projectId = null);
    TaskPage TarihsizGorevleriGetir(string? search = null, Status? status = null, Priority? priority = null,
        int page = 1, int pageSize = 10, Guid? projectId = null);
}
