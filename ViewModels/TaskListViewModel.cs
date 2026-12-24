using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.ViewModels;

public class TaskListViewModel
{
    public IReadOnlyList<ProjectUserViewModel> Assignees { get; init; } = [];
    public string? MyTasksView { get; init; }
    public required string ProjectName { get; init; }
    public Project? Project { get; init; }
    public required List<TaskItem> Tasks { get; init; }
    public string ViewMode { get; init; } = "list";
    public TaskFilterViewModel Filter { get; init; } = new();
    public TaskSummary Summary { get; init; } = new();
    public DateOnly Today { get; init; }
    public TaskPage Pagination { get; init; } = new();
}
