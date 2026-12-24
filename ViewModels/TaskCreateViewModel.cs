using Microsoft.AspNetCore.Mvc.ModelBinding;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.ViewModels;

public class TaskCreateViewModel : TaskFormViewModel
{
    public string? ReturnView { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? ReturnProjectId { get; set; }
    [BindNever] public IReadOnlyList<Project> Projects { get; set; } = [];
}
