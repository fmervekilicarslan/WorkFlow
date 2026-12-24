using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.ViewModels;

public sealed class ProjectDetailsViewModel
{
    public required Project Project { get; init; }
    public required TaskSummary Summary { get; init; }
}
