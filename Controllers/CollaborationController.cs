using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Interfaces;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class CollaborationController(ICollaborationService collaboration, IProjectService projects, WorkFlowDbContext db) : Controller
{
    [HttpGet]
    public IActionResult Members(Guid? projectId, string? search = null)
    {
        if (!ModelState.IsValid || search?.Length > 200) return BadRequest();
        if (!projectId.HasValue)
            return Json(collaboration.GetDefaultMembers().Select(member => new { member.UserId, member.Name, member.Role, photoUrl = (string?)null }));
        var project = projects.GetProject(projectId.Value);
        if (project is null) return NotFound();
        var members = collaboration.GetMembers(project.Id);
        return Json(members.Where(member => string.IsNullOrWhiteSpace(search) || member.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(member => new { member.UserId, member.Name, member.Role,
                photoUrl = member.PhotoKey.HasValue ? Url.Action(nameof(Avatar), new { projectId = project.Id, userId = member.UserId }) : null }));
    }

    [HttpGet]
    public IActionResult Avatar(Guid projectId, string userId)
    {
        if (projects.GetProject(projectId) is null) return NotFound();
        var photo = db.ProjectMembers.AsNoTracking().Where(member => member.ProjectId == projectId && member.UserId == userId)
            .Select(member => member.User.PhotoData).SingleOrDefault();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return photo is { Length: > 0 } ? File(photo, "image/jpeg") : NotFound();
    }
}
