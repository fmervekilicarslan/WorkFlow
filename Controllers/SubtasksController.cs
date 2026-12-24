using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[AutoValidateAntiforgeryToken]
public sealed class SubtasksController(WorkFlowDbContext db, ICurrentUser currentUser) : Controller
{
    private readonly ProjectAuthorization access = new(db, currentUser);

    [HttpGet]
    public IActionResult Index(Guid taskId)
    {
        var task = access.AccessibleTasks().AsNoTracking().Include(t => t.Project).SingleOrDefault(t => t.Id == taskId);
        if (task?.Project is null || !access.Permissions(task.Project).CanView) return NotFound();
        var rows = TaskWorkspaceService.ReadSubtasks(db, access.AccessibleTasks().Where(t => t.Id == taskId));
        return View(new SubtaskList(task, rows));
    }

    [HttpPost]
    public IActionResult Create(Guid taskId, string title) =>
        Write(taskId, () =>
        {
            if (!ValidTitle(title)) return BadRequest("Alt görev başlığı 1–120 karakter olmalıdır.");
            db.Subtasks.Add(new Subtask { TaskId = taskId, Title = title.Trim() });
            return null;
        });

    [HttpPost]
    public IActionResult Update(Guid taskId, Guid id, Guid version, string title, bool completed) =>
        WriteExisting(taskId, id, version, row =>
        {
            if (!ValidTitle(title)) return BadRequest("Alt görev başlığı 1–120 karakter olmalıdır.");
            row.Title = title.Trim();
            row.Completed = completed;
            row.Version = Guid.NewGuid();
            return null;
        });

    [HttpPost]
    public IActionResult Delete(Guid taskId, Guid id, Guid version) =>
        WriteExisting(taskId, id, version, row => { db.Subtasks.Remove(row); return null; });

    private static bool ValidTitle(string? title) => !string.IsNullOrWhiteSpace(title) && title.Trim().Length <= 120;

    private IActionResult WriteExisting(Guid taskId, Guid id, Guid version, Func<Subtask, IActionResult?> change) =>
        Write(taskId, () =>
        {
            var row = db.Subtasks.SingleOrDefault(s => s.TaskId == taskId && s.Id == id);
            if (row is null) return NotFound();
            if (row.Version != version) return Conflict("Alt görev değişti. Listeyi yenileyin.");
            return change(row);
        });

    private IActionResult Write(Guid taskId, Func<IActionResult?> change)
    {
        using var transaction = db.Database.BeginTransaction();
        var projectId = access.AccessibleTasks().Where(t => t.Id == taskId).Select(t => (Guid?)t.ProjectId).SingleOrDefault();
        if (!projectId.HasValue || access.Lock(projectId.Value)?.Permissions.CanEditTask != true ||
            !db.Tasks.Any(t => t.Id == taskId && t.ProjectId == projectId)) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        var error = change();
        if (error is not null) return error;
        db.SaveChanges();
        transaction.Commit();
        if (Request.HasFormContentType && Request.Form["returnToDetails"] == "true")
        {
            var scoped = Request.Form["projectScope"] == "true";
            return RedirectToAction("Details", "Tasks", new { id = taskId, projectId = scoped ? projectId : null }, "subtasks");
        }
        return RedirectToAction(nameof(Index), new { taskId });
    }
}
