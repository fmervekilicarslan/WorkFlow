using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.ViewModels;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.Services;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ProjectsController(IProjectService projects, ITaskService tasks, ICollaborationService? collaboration = null,
    TaskWorkspaceService? workspace = null) : Controller
{
    [HttpGet]
    public IActionResult Index()
    {
        var accessible = projects.GetProjects();
        return View(new ProjectIndexViewModel
        {
            Projects = accessible, Cards = workspace?.Cards(accessible) ?? new Dictionary<Guid, ProjectCardViewModel>()
        });
    }

    [HttpGet]
    public IActionResult Details(Guid id)
    {
        var project = projects.GetProject(id);
        if (project is null) return NotFound();
        ViewData["SelectedProject"] = project;
        return View(new ProjectDetailsViewModel { Project = project, Summary = tasks.OzetGetir(id) });
    }

    [HttpGet]
    public IActionResult Create() => View(new ProjectFormViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Create(ProjectFormViewModel model)
    {
        if (!ModelState.IsValid) return View(model);
        try
        {
            var project = projects.Create(model.Name, model.Description, model.Code, model.Color, model.Icon);
            TempData["Success"] = "Proje oluşturuldu.";
            return RedirectToAction(nameof(Details), new { id = project.Id });
        }
        catch (GecersizGorevException ex) { ModelState.AddModelError(string.Empty, ex.Message); }
        catch (DbUpdateException) { ModelState.AddModelError(string.Empty, "Proje kaydedilemedi. Lütfen tekrar deneyin."); }
        return View(model);
    }

    [HttpGet]
    public IActionResult Edit(Guid id)
    {
        var project = projects.GetProject(id);
        if (project is null || !project.Permissions.CanManageProject) return NotFound();
        ViewData["SelectedProject"] = project;
        return View(new ProjectFormViewModel
        {
            Id = id, Name = project.Name, Description = project.Description, Code = project.Code,
            Color = project.Color, Icon = project.Icon, TaskCodePrefix = project.TaskCodePrefix
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Edit(Guid id, ProjectFormViewModel model)
    {
        var project = projects.GetProject(id);
        if (project is null || !project.Permissions.CanManageProject) return NotFound();
        ViewData["SelectedProject"] = project;
        model.Id = id;
        model.TaskCodePrefix = project.TaskCodePrefix;
        if (!ModelState.IsValid) return View(model);
        try
        {
            if (!projects.Update(id, model.Name, model.Description, model.Code, model.Color, model.Icon)) return NotFound();
            TempData["Success"] = "Proje güncellendi.";
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (GecersizGorevException ex) { ModelState.AddModelError(string.Empty, ex.Message); }
        catch (DbUpdateException) { ModelState.AddModelError(string.Empty, "Proje kaydedilemedi. Lütfen tekrar deneyin."); }
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Archive(Guid id) => ChangeArchiveState(id, true);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Restore(Guid id) => ChangeArchiveState(id, false);

    [HttpGet]
    public IActionResult Members(Guid id)
    {
        var project = projects.GetProject(id);
        if (project is null || collaboration is null) return NotFound();
        ViewData["SelectedProject"] = project;
        return View(new ProjectMembersViewModel
        {
            Project = project, Members = collaboration.GetMembers(id), Invitations = collaboration.GetInvitations(id),
            InviteEmail = TempData["InviteEmail"] as string,
            InviteRole = TempData["InviteRole"] is int role && Enum.IsDefined(typeof(ProjectRole), role) ? (ProjectRole)role : ProjectRole.Member
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Invite(Guid id, string email, ProjectRole role)
    {
        TempData["InviteEmail"] = email;
        TempData["InviteRole"] = (int)role;
        return MemberAction(id, () =>
        {
            if (!ModelState.IsValid) throw new GecersizGorevException("Geçerli bir e-posta ve rol seçin.");
            collaboration!.Invite(id, email, role);
            TempData.Remove("InviteEmail");
            TempData.Remove("InviteRole");
            return true;
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult ChangeRole(Guid id, string userId, ProjectRole role) => MemberAction(id, () => ModelState.IsValid && collaboration!.ChangeRole(id, userId, role));

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult RemoveMember(Guid id, string userId) => MemberAction(id, () => ModelState.IsValid && collaboration!.RemoveMember(id, userId));

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult CancelInvitation(Guid id, Guid invitationId) => MemberAction(id, () => ModelState.IsValid && collaboration!.Cancel(id, invitationId));

    private IActionResult MemberAction(Guid id, Func<bool> action)
    {
        var project = projects.GetProject(id);
        if (project is null || !project.Permissions.CanManageMembers || collaboration is null) return NotFound();
        try
        {
            if (!action()) return NotFound();
            TempData["Success"] = "Üye bilgileri güncellendi.";
        }
        catch (GecersizGorevException ex) { TempData["Error"] = ex.Message; }
        catch (DbUpdateException) { TempData["Error"] = "İşlem kaydedilemedi. Sayfayı yenileyip tekrar deneyin."; }
        return RedirectToAction(nameof(Members), new { id });
    }

    private IActionResult ChangeArchiveState(Guid id, bool archived)
    {
        try
        {
            if (!projects.SetArchived(id, archived)) return NotFound();
            TempData["Success"] = archived ? "Proje arşivlendi." : "Proje arşivden çıkarıldı.";
        }
        catch (DbUpdateException)
        {
            TempData["Error"] = "Proje durumu kaydedilemedi. Lütfen tekrar deneyin.";
        }
        return RedirectToAction(nameof(Details), new { id });
    }
}
