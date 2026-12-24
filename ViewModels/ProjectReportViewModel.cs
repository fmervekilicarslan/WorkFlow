using WorkFlow.Mvc.Enums;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.ViewModels;

public sealed record ProjectReportCount(Status Status, Priority Priority, TaskKind Kind, int Count);

public sealed class ProjectReportViewModel
{
    public required Project Project { get; init; }
    public required List<ProjectReportCount> Counts { get; init; }
}
