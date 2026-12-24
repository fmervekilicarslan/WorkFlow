namespace WorkFlow.Mvc.Models;

public sealed record ProjectPermissions(ProjectRole? Role = null, bool Archived = false)
{
    public bool CanView => Role.HasValue;
    public bool CanCreateTask => !Archived && Role is ProjectRole.Owner or ProjectRole.Admin or ProjectRole.Member;
    public bool CanEditTask => CanCreateTask;
    public bool CanDeleteTask => CanCreateTask;
    public bool CanAssignTask => CanCreateTask;
    public bool CanManageMembers => !Archived && Role is ProjectRole.Owner or ProjectRole.Admin;
    public bool CanManageProject => !Archived && Role is ProjectRole.Owner or ProjectRole.Admin;
    public bool CanArchiveProject => Role == ProjectRole.Owner;
}
