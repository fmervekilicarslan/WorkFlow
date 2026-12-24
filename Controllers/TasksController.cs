using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.ViewModels;
using WorkFlow.Mvc.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class TasksController : Controller
{
    private readonly ITaskService _taskService;
    private readonly IProjectService _projects;
    private readonly ICollaborationService? _collaboration;
    private readonly ICurrentUser? _currentUser;
    private readonly TaskWorkspaceService? _workspace;

    public TasksController(ITaskService taskService, IProjectService projects, ICollaborationService? collaboration = null,
        ICurrentUser? currentUser = null, TaskWorkspaceService? workspace = null)
    {
        _taskService = taskService;
        _projects = projects;
        _collaboration = collaboration;
        _currentUser = currentUser;
        _workspace = workspace;
    }

    public IActionResult Index([Bind(Prefix = "Filter")] TaskFilterViewModel filter, string? view = null, Guid? projectId = null, string? scope = null)
    {
        if (scope is not (null or "assigned" or "created" or "all")) return BadRequest();
        var project = SelectProject(projectId);
        if (InvalidProjectScope(projectId, project)) return MissingTask();
        //ViewModel, View'ın yani kullanıcının gördüğü ekranın
        //ihtiyaç duyduğu verileri taşımak için kullanılan sınıftır.
        
        //TaskListViewModel → Görevleri listelemek için.
        var isBoard = string.Equals(view, "board", StringComparison.OrdinalIgnoreCase);
        if (isBoard)
        {
            foreach (var field in new[] { nameof(filter.Status), nameof(filter.Page), nameof(filter.PageSize), nameof(filter.Sort) })
                ModelState.Remove($"Filter.{field}");
        }

        var page = new TaskPage();
        List<TaskItem> tasks = [];
        if (ModelState.IsValid)
        {
            if (isBoard)
            {
                tasks = _taskService.TumGorevleriGetir(filter.Search, null, filter.Priority, projectId, filter.AssigneeId, scope);
            }
            else
            {
                page = _taskService.SayfaliGorevleriGetir(filter.Search, filter.Status, filter.Priority, filter.Sort, filter.Page, filter.PageSize, projectId, filter.AssigneeId, scope);
                tasks = page.Items;
                filter.Page = page.Page;
            }
        }
        return View("Index", new TaskListViewModel
        {
            MyTasksView = scope,
            Assignees = project is not null ? _collaboration?.GetMembers(project.Id) ?? [] : AccessibleMembers(),
            ProjectName = project?.Name ?? "Tüm görevler",
            Project = project,
            Tasks = tasks,
            ViewMode = isBoard ? "board" : "list",
            Pagination = page,
            Filter = filter,
            Summary = _taskService.OzetGetir(projectId, scope),
            Today = TaskDates.LocalDate(DateTime.UtcNow)
        });
    }

    [HttpGet]
    public IActionResult MyTasks([Bind(Prefix = "Filter")] TaskFilterViewModel filter, string scope = "assigned", string? view = null)
    {
        if (scope is not ("assigned" or "created" or "all")) return BadRequest();
        return Index(filter, view, null, scope);
    }

    private IReadOnlyList<ProjectUserViewModel> AccessibleMembers() => _collaboration is null ? [] :
        _projects.GetProjects().SelectMany(project => _collaboration.GetMembers(project.Id))
            .DistinctBy(member => member.UserId).OrderBy(member => member.Name).ToList();

    private void PopulateAssignees(TaskFormViewModel model, Guid? projectId)
    {
        model.CurrentUserId = _currentUser?.UserId;
        model.Assignees = projectId.HasValue ? _collaboration?.GetMembers(projectId.Value) ?? [] : _collaboration?.GetDefaultMembers() ?? [];
    }

    [HttpGet]
    public IActionResult Details(Guid id, Guid? projectId = null)
    {
        var task = _taskService.GorevGetir(id);
        if (task is null || !TaskMatchesScope(task, projectId)) return MissingTask();
        return View(new TaskDetailsViewModel
        {
            Task = task, ProjectId = projectId, Today = TaskDates.LocalDate(DateTime.UtcNow),
            Workspace = _workspace?.Read(task) ?? new TaskWorkspaceViewModel(),
            Members = task.Permissions.CanEditTask ? _collaboration?.GetMembers(task.ProjectId) ?? [] : [],
            CurrentUserId = _currentUser?.UserId
        });
    }

    [HttpGet]
    public IActionResult Edit(Guid id, Guid? projectId = null)
    {
        var task = _taskService.GorevGetir(id);
        if (task is null || !TaskMatchesScope(task, projectId) || !task.Permissions.CanEditTask) return MissingTask();
        var model = new TaskEditViewModel
        {
            ProjectId = projectId, Project = task.Project,
            Id = task.Id, Code = task.Code, Title = task.Title, Description = task.Description,
            Priority = task.Priority, Status = task.Status, Kind = task.Kind,
            DueDate = task.DueDate.HasValue ? TaskDates.LocalDate(task.DueDate.Value) : null,
            AssigneeId = task.AssigneeId, Version = task.Version
        };
        PopulateAssignees(model, task.ProjectId);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Edit(Guid id, TaskEditViewModel model, Guid? projectId = null)
    {
        var existing = _taskService.GorevGetir(id);
        if (existing is null || !TaskMatchesScope(existing, projectId) || !existing.Permissions.CanEditTask) return MissingTask();
        model.Id = existing.Id;
        model.Code = existing.Code;
        model.ProjectId = projectId;
        model.Project = existing.Project;
        if (Request.HasFormContentType && !Request.Form.ContainsKey(nameof(model.AssigneeId)))
            model.AssigneeId = existing.AssigneeId;
        if (Request.HasFormContentType && !Request.Form.ContainsKey(nameof(model.Kind)))
            model.Kind = existing.Kind;
        PopulateAssignees(model, existing.ProjectId);
        NormalizeFormErrors(model);
        if (!ModelState.IsValid) return View(model);
        try
        {
            if (!_taskService.GorevGuncelleAtamayla(id, model.Title, model.Description, model.Priority, model.Status,
                model.DueDate.HasValue ? TaskDates.ToUtc(model.DueDate.Value) : null, model.AssigneeId, model.Version, model.Kind)) return MissingTask();
            TempData["Success"] = "Görev güncellendi.";
            return RedirectToAction(nameof(Details), new { id, projectId });
        }
        catch (GecersizGorevException ex) { ModelState.AddModelError(string.Empty, ex.Message); }
        catch (DbUpdateException) { ModelState.AddModelError(string.Empty, "Görev kaydedilemedi. Bilgileriniz korundu; tekrar deneyin."); }
        return View(model);
    }

    private ViewResult MissingTask()
    {
        Response.StatusCode = StatusCodes.Status404NotFound;
        return View("NotFound");
    }

    private Project? SelectProject(Guid? projectId)
    {
        if (!projectId.HasValue) return null;
        var project = _projects.GetProject(projectId.Value);
        ViewData["SelectedProject"] = project;
        return project;
    }

    private bool InvalidProjectScope(Guid? projectId, Project? project) =>
        (ModelState[nameof(projectId)]?.Errors.Count ?? 0) > 0 || (projectId.HasValue && project is null);

    private bool TaskMatchesScope(TaskItem task, Guid? projectId)
    {
        if ((ModelState[nameof(projectId)]?.Errors.Count ?? 0) > 0 || (projectId.HasValue && task.ProjectId != projectId))
            return false;
        if (projectId.HasValue) ViewData["SelectedProject"] = task.Project;
        return true;
    }

    [HttpGet]
    //[HttpGet] nedir?
    //Bu bir attribute.
    // ASP.NET Core MVC'ye bu action'ın HTTP GET isteklerini karşılaması gerektiğini belirtir.
    
    //TaskCreateViewModel → Yeni görev bilgilerini almak için.
    
    public IActionResult Create(Status? status = null, string? view = null, Guid? projectId = null)
        => CreateScreen(status, view, projectId, quick: false);

    [HttpGet]
    public IActionResult QuickCreate(Status? status = null, string? view = null, Guid? projectId = null)
        => CreateScreen(status, view, projectId, quick: true);

    private IActionResult CreateScreen(Status? status, string? view, Guid? projectId, bool quick)
    {
        var project = SelectProject(projectId);
        if (InvalidProjectScope(projectId, project) || (project is not null && !project.Permissions.CanCreateTask)) return MissingTask();
        var model = new TaskCreateViewModel
        {
            Status = status.HasValue && Enum.IsDefined(status.Value) ? status.Value : Status.Todo,
            ReturnView = view == "board" ? "board" : null,
            ProjectId = projectId,
            ReturnProjectId = projectId,
            Projects = _projects.GetProjects().Where(item => item.Permissions.CanCreateTask).ToList()
        };
        if (!model.ProjectId.HasValue)
            model.ProjectId = model.Projects.FirstOrDefault(item => item.IsDefault && item.OwnerId == _currentUser?.UserId)?.Id;
        PopulateAssignees(model, model.ProjectId);
        // GET sorgusundaki geçersiz enum değerleri boş formun gönderim hatası değildir.
        ModelState.Clear();
        return quick ? PartialView("_QuickCreate", model) : View("Create", model);
    }
    //kullanıcı görev ekleme sayfasını açtığında boş bir form gösterilmesi amaçlanıyor.

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Create(TaskCreateViewModel model, [FromQuery] bool quick = false)
    {
        var origin = SelectProject(model.ReturnProjectId);
        if ((ModelState[nameof(model.ReturnProjectId)]?.Errors.Count ?? 0) > 0 ||
            (model.ReturnProjectId.HasValue && origin is null)) return MissingTask();
        model.Projects = _projects.GetProjects().Where(item => item.Permissions.CanCreateTask).ToList();
        if (model.ProjectId.HasValue && model.Projects.All(project => project.Id != model.ProjectId.Value)) return MissingTask();
        PopulateAssignees(model, model.ProjectId);
        model.ReturnView = model.ReturnView == "board" ? "board" : null;
        ModelState.Remove(nameof(model.ReturnView));
        NormalizeFormErrors(model);

        if (string.IsNullOrWhiteSpace(model.Title) &&
            (ModelState[nameof(model.Title)]?.Errors.Count ?? 0) == 0)
        {
            //ModelState'e, adı Title olan alan için "Başlık boş olamaz." hatasını ekle.
            ModelState.AddModelError(nameof(model.Title), "Görev başlığı boş bırakılamaz.");
        }
           //IsValid -> Geçerli mi?
        if (!ModelState.IsValid)//Burada ModelState nesnesinin doğrulama durumu kontrol edilir.
        //Eğer ModelState geçerli değilse, yani doğrulama hatası varsa formu tekrar göster.
        {
            //Buradaki view metodunu ben ayrıca tanımlamadım.
            //Kalıtım aldığım hazır Controller sınıfı sayesinde kullanabiliyorum.
            //Frameworkten gelen hazır metot.
            return CreateError(model, quick);
        }
        // Burada görevin başlığı daha eklenmedi!!!

        try
        {
            //Trim() → Metnin başındaki ve sonundaki boşlukları kaldırır.
            //?. → Nesne null değilse ilgili işlemi gerçekleştirir.
            //?? → Sol taraf null ise sağdaki değeri kullanır.
            var task = new TaskItem(model.Title.Trim(), model.Description?.Trim() ?? string.Empty,
                model.Priority, model.Status)
            {
                DueDate = model.DueDate.HasValue ? TaskDates.ToUtc(model.DueDate.Value) : null,
                AssigneeId = model.AssigneeId, Kind = model.Kind
            };
            _taskService.GorevEkle(task, model.ProjectId);
            
            //TempData, genellikle bir sonraki istekte gösterilmek üzere kısa süreli mesaj saklamak için kullanılır.
            /*Örneğin kullanıcı görev ekledikten sonra görev listesine yönlendirildiğinde ekranda şu mesaj gösterilebilir:
             Görev eklendi.
             Tabii bunun görünmesi için View tarafında TempData["Success"] değerini okuyup gösteren kod bulunmalıdır.*/
            TempData["Success"] = "Görev eklendi.";
            
            //Mevcut action'ı bitir ve tarayıcıyı aynı Controller içerisindeki Index action'ına yönlendir.
            var projectId = model.ReturnProjectId.HasValue ? task.ProjectId : (Guid?)null;
            if (quick) return Json(new { redirectUrl = Url.Action(nameof(Details), new { id = task.Id, projectId }) });
            return RedirectToAction(nameof(Index), new { view = model.ReturnView, projectId });
        }
        catch (GecersizGorevException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return CreateError(model, quick);
        }
        catch (DbUpdateException)
        {
            ModelState.AddModelError(string.Empty, "Görev kaydedilemedi. Bilgileriniz korundu; tekrar deneyin.");
            return CreateError(model, quick);
        }
    }

    private IActionResult CreateError(TaskCreateViewModel model, bool quick)
    {
        if (!quick) return View("Create", model);
        var result = PartialView("_QuickCreate", model);
        result.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return result;
    }

    private void NormalizeFormErrors(TaskFormViewModel model)
    {
        foreach (var (field, message) in new[]
                 {
                     (nameof(model.Priority), "Geçerli bir öncelik seçin."),
                     (nameof(model.Kind), "Geçerli bir görev türü seçin."),
                     (nameof(model.Status), "Geçerli bir durum seçin.")
                 })
        {
            if (ModelState[field] is { Errors.Count: > 0 } entry)
            {
                entry.Errors.Clear();
                ModelState.AddModelError(field, message);
            }
        }

        if (!model.DueDate.HasValue && ModelState[nameof(model.DueDate)] is { Errors.Count: > 0 } dateEntry)
        {
            dateEntry.Errors.Clear();
            ModelState.AddModelError(nameof(model.DueDate), "Geçerli bir son teslim tarihi girin.");
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Delete(Guid gorevId, [Bind(Prefix = "Filter")] TaskFilterViewModel? filter = null, Guid? projectId = null)
    {
        var task = _taskService.GorevGetir(gorevId);
        if (task is null || !TaskMatchesScope(task, projectId) || !task.Permissions.CanDeleteTask) return MissingTask();
        try
        {
            _taskService.GorevSil(gorevId);
            
            //TempData özellikle yönlendirme sonrasında mesaj göstermek amacıyla kullanılır.
            TempData["Success"] = "Görev silindi.";
        }
        catch (GecersizGorevException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (DbUpdateException)
        {
            TempData["Error"] = "Görev silinemedi. Listeyi yenileyip tekrar deneyin.";
        }
        //tarayıcıyı görev listesi action'ına yönlendirir.
        return ReturnToList(filter, projectId);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    /*ASP.NET Core MVC'de gelen isteğin geçerli bir antiforgery token içerip içermediğini kontrol ederek CSRF saldırılarına karşı koruma sağlamaya yardımcı olan bir attribute'tur.

     CSRF (Cross-Site Request Forgery), kullanıcının oturumundan yararlanılarak onun bilgisi dışında başka bir siteden istek gönderilmesine dayanan saldırı türüdür.

     Örneğin kötü niyetli bir site, kullanıcının oturumundan yararlanarak uygulamana görev silme isteği göndermeye çalışabilir.

     Antiforgery token kontrolü, bu tür sahte istekleri engellemeye yardımcı olur.

     Bu attribute'un düzgün çalışabilmesi için isteği gönderen formun da uygun token'ı içermesi gerekir.*/
    public IActionResult UpdateStatus(Guid gorevId, Status? yeniDurum, [Bind(Prefix = "Filter")] TaskFilterViewModel? filter = null, Guid? projectId = null)
    {
        if ((ModelState[nameof(projectId)]?.Errors.Count ?? 0) > 0) return MissingTask();
        if (!ModelState.IsValid || !yeniDurum.HasValue || !Enum.IsDefined(yeniDurum.Value))
        {
            TempData["Error"] = "Geçerli bir görev ve durum seçin.";
            return ReturnToList(null, projectId);
        }
        var task = _taskService.GorevGetir(gorevId);
        if (task is null || !TaskMatchesScope(task, projectId) || !task.Permissions.CanEditTask) return MissingTask();
        try
        {
            _taskService.GorevDurumunuGuncelle(gorevId, yeniDurum.Value);
            TempData["Success"] = "Görev durumu güncellendi.";
        }
        catch (GecersizGorevException ex)
        {
            TempData["Error"] = ex.Message;
        }

        catch (DbUpdateException)
        {
            TempData["Error"] = "Durum kaydedilemedi. Listeyi yenileyip tekrar deneyin.";
        }
        return ReturnToList(filter, projectId);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult UpdateBoardStatus(Guid? gorevId, Status? yeniDurum, Guid? projectId = null)
    {
        if ((ModelState[nameof(projectId)]?.Errors.Count ?? 0) > 0)
            return NotFound(new { success = false, message = "Güncellenecek görev bulunamadı. Panoyu yenileyin." });
        if (!ModelState.IsValid || !gorevId.HasValue || gorevId.Value == Guid.Empty ||
            !yeniDurum.HasValue || !Enum.IsDefined(yeniDurum.Value))
        {
            return BadRequest(new { success = false, message = "Geçerli bir görev ve durum seçin." });
        }

        try
        {
            var task = _taskService.GorevGetir(gorevId.Value);
            if (task is null || !TaskMatchesScope(task, projectId) || !task.Permissions.CanEditTask)
                return NotFound(new { success = false, message = "Güncellenecek görev bulunamadı. Panoyu yenileyin." });

            _taskService.GorevDurumunuGuncelle(gorevId.Value, yeniDurum.Value);
            return Ok(new
            {
                success = true,
                taskId = gorevId.Value,
                status = (int)yeniDurum.Value,
                message = "Görev durumu güncellendi."
            });
        }
        catch (GecersizGorevException)
        {
            return NotFound(new { success = false, message = "Güncellenecek görev bulunamadı. Panoyu yenileyin." });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { success = false, message = "Görev başka bir işlemde değişti. Panoyu yenileyip tekrar deneyin." });
        }
        catch (DbUpdateException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { success = false, message = "Durum kaydedilemedi. Lütfen tekrar deneyin." });
        }
        catch (NpgsqlException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { success = false, message = "Veritabanına ulaşılamadı. Lütfen tekrar deneyin." });
        }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Assign(Guid id, string? assigneeId, Guid? projectId = null)
    {
        var task = _taskService.GorevGetir(id);
        if (!ModelState.IsValid || task is null || !TaskMatchesScope(task, projectId) || !task.Permissions.CanAssignTask) return MissingTask();
        try
        {
            if (!_taskService.Assign(id, assigneeId)) return MissingTask();
            TempData["Success"] = "Görev ataması güncellendi.";
        }
        catch (GecersizGorevException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Details), new { id, projectId });
    }

    private IActionResult ReturnToList(TaskFilterViewModel? filter, Guid? projectId) => RedirectToAction(nameof(Index),
        filter is null || !ModelState.IsValid ? new { projectId } : new Microsoft.AspNetCore.Routing.RouteValueDictionary
        {
            ["projectId"] = projectId,
            ["Filter.Search"] = filter.Search, ["Filter.Status"] = filter.Status,
            ["Filter.Priority"] = filter.Priority, ["Filter.Sort"] = filter.Sort,
            ["Filter.AssigneeId"] = filter.AssigneeId,
            ["Filter.Page"] = filter.Page, ["Filter.PageSize"] = filter.PageSize
        });
/*ResponseCache nedir?
 ASP.NET Core MVC'de bir HTTP yanıtının önbelleğe alınmasıyla ilgili ayarları belirlemek için kullanılan attribute'tur.

Cache (önbellek) nedir?
Önbellek, daha önce elde edilmiş verilerin veya yanıtların tekrar kullanılmak üzere geçici olarak saklanmasıdır.

Amaç genellikle performansı artırmak ve gereksiz işlemleri azaltmaktır.

Ancak hata sayfalarında eski veya kullanıcıya özel hata bilgilerinin önbellekte saklanmasını istemeyebiliriz.

Bu nedenle Error() metodunda önbellekleme kısıtlanmış*/
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    /*Parametre	Genel anlamı
Duration = 0	Önbellekleme süresini 0 saniye olarak ayarlar.
Location = ResponseCacheLocation.None	Yanıtın önbellekte tutulabileceği bir konum belirtmez; istemci ve aracı önbellekler için saklamama yönergelerine katkı sağlar.
NoStore = true	HTTP yanıtının saklanmaması gerektiğini belirtir.
Bu ayarlar HTTP yanıt başlıkları üzerinden önbellek davranışını yönlendirmek içindir.
ResponseCacheLocation.None içindeki None ne demek?
ResponseCacheLocation, ASP.NET Core MVC'nin hazır bir enum türüdür.

None, burada önbellekleme konumu seçilmediğini ifade eden enum üyesidir.*/
    //Hata sayfası metodu
    [AllowAnonymous]
    public IActionResult Error() => View();
}
