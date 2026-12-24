using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Services;
using WorkFlow.Mvc.ViewModels;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ProjectReportsController(WorkFlowDbContext db, ICurrentUser currentUser, IProjectService projects) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(Guid id)
    {
        var project = projects.GetProject(id);
        if (project is null) return NotFound();

        var tasks = new ProjectAuthorization(db, currentUser).AccessibleTasks()
            .AsNoTracking().Where(task => task.ProjectId == id);
        var counts = await tasks.GroupBy(task => new { task.Status, task.Priority, task.Kind })
            .Select(group => new ProjectReportCount(group.Key.Status, group.Key.Priority, group.Key.Kind, group.Count()))
            .ToListAsync();

        // Recheck access after the aggregate query in case membership changed during the request.
        project = projects.GetProject(id);
        if (project is null) return NotFound();
        ViewData["SelectedProject"] = project;
        return View(new ProjectReportViewModel { Project = project, Counts = counts });
    }
}
