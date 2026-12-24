using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WorkFlow.Mvc.Services;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class NotificationsController(TaskWorkspaceService workspace) : Controller
{
    [HttpGet]
    public IActionResult Index() => View(workspace.Notifications());

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult MarkRead(Guid id, string source = "task") =>
        workspace.MarkRead(id, source) ? RedirectToAction(nameof(Index)) : NotFound();
}
