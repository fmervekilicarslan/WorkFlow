using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.ViewModels;

namespace WorkFlow.Mvc.Interfaces;

public interface ICollaborationService
{
    IReadOnlyList<ProjectUserViewModel> GetMembers(Guid projectId);
    IReadOnlyList<ProjectUserViewModel> GetDefaultMembers();
    List<ProjectInvitation> GetInvitations(Guid projectId);
    List<ProjectInvitation> GetMyInvitations();
    ProjectInvitation Invite(Guid projectId, string email, ProjectRole role);
    bool Respond(Guid invitationId, bool accept);
    bool Cancel(Guid projectId, Guid invitationId);
    bool ChangeRole(Guid projectId, string userId, ProjectRole role);
    bool RemoveMember(Guid projectId, string userId);
}
