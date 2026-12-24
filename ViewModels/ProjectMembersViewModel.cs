using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.ViewModels;

public sealed record ProjectUserViewModel(string UserId, string Name, string Email, Guid? PhotoKey, ProjectRole Role);

public sealed class ProjectMembersViewModel
{
    public required Project Project { get; init; }
    public IReadOnlyList<ProjectUserViewModel> Members { get; init; } = [];
    public IReadOnlyList<ProjectInvitation> Invitations { get; init; } = [];
    public string? InviteEmail { get; set; }
    public ProjectRole InviteRole { get; set; } = ProjectRole.Member;
}
