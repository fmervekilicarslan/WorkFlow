using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Services;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class TaskWorkspaceController(TaskWorkspaceService workspace, ITaskService tasks) : Controller
{
    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult EditField(Guid id, Guid? version, string field, string? value) => Change(id, () =>
    {
        if (!version.HasValue) throw new GecersizGorevException("Görevi yeniden açıp tekrar deneyin.");
        var saved = workspace.EditField(id, version.Value, field, value);
        return new { version = saved.Version, value = saved.Value, message = "Görev güncellendi." };
    });

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult AddComment(Guid id, string? body, string[] mentionIds) =>
        Change(id, () => { workspace.AddComment(id, body, mentionIds); return null; });

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult EditComment(Guid id, Guid commentId, Guid version, string? body, string[] mentionIds) =>
        Change(id, () => { workspace.EditComment(id, commentId, version, body, mentionIds); return null; });

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult DeleteComment(Guid id, Guid commentId, Guid version) =>
        Change(id, () => { workspace.DeleteComment(id, commentId, version); return null; });

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult SetFollowing(Guid id, bool follow) =>
        Change(id, () => { workspace.SetFollowing(id, follow); return null; });

    [HttpPost, ValidateAntiForgeryToken]
    [RequestSizeLimit(TaskAttachmentContent.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = TaskAttachmentContent.MaxRequestBytes)]
    public async Task<IActionResult> Upload(Guid id, IFormFile? file, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return Failure(id, 400, "Dosya isteği doğrulanamadı.");
        var task = tasks.GorevGetir(id);
        if (task is null) return Failure(id, 404, "Görev bulunamadı.");
        if (!task.Permissions.CanEditTask) return Failure(id, 403, "Bu görev salt okunur.");
        try
        {
            var content = await TaskAttachmentContent.ReadAsync(file, cancellationToken);
            return Change(id, () => { workspace.Upload(id, content); return null; });
        }
        catch (GecersizGorevException error) { return Failure(id, 400, error.Message); }
        catch (EndOfStreamException) { return Failure(id, 400, "Dosyanın tamamı okunamadı."); }
    }

    [HttpGet]
    public IActionResult Download(Guid id, bool preview = false)
    {
        var attachment = workspace.Download(id);
        if (attachment is null) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        return preview && TaskWorkspaceService.IsImage(attachment.ContentType)
            ? File(attachment.Data, attachment.ContentType)
            : File(attachment.Data, attachment.ContentType, attachment.Name);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult RemoveAttachment(Guid id, Guid attachmentId) =>
        Change(id, () => { workspace.RemoveAttachment(id, attachmentId); return null; });

    private bool IsJson => Request.Headers.Accept.Any(value =>
        value?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true);

    private IActionResult Change(Guid id, Func<object?> write)
    {
        if (!ModelState.IsValid) return Failure(id, 400, "Gönderilen bilgileri kontrol edin.");
        try
        {
            var result = write();
            return IsJson ? Json(result ?? new { message = "Değişiklik kaydedildi." }) : Back(id);
        }
        catch (TaskWorkspaceException error) { return Failure(id, error.Status, error.Message); }
        catch (GecersizGorevException error) { return Failure(id, 400, error.Message); }
        catch (DbUpdateConcurrencyException) { return Failure(id, 409, "Bu kayıt değişti. Sayfayı yenileyip tekrar deneyin."); }
        catch (DbUpdateException) { return Failure(id, 409, "Değişiklik kaydedilemedi. Sayfayı yenileyip tekrar deneyin."); }
    }

    private IActionResult Failure(Guid id, int status, string message)
    {
        if (IsJson) return StatusCode(status, new { message });
        if (status is 403 or 404) return StatusCode(status);
        TempData["Error"] = message;
        return Back(id);
    }

    private RedirectToActionResult Back(Guid id) => RedirectToAction("Details", "Tasks", new { id });
}
