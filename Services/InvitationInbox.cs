using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;
using WorkFlow.Mvc.ViewModels;

namespace WorkFlow.Mvc.Services;

internal sealed class InvitationInbox(WorkFlowDbContext db, ICurrentUser currentUser)
{
    internal const string Incoming = "invitation";
    internal const string Response = "invitation-response";
    internal const string IncomingProvider = "WorkFlow.InvitationInbox";
    internal const string ResponseProvider = "WorkFlow.InvitationResponses";

    private IQueryable<ProjectInvitation> IncomingFor(string userId) => db.ProjectInvitations
        .Where(item => item.InviteeId == userId && item.InvitedById != userId && item.Status == InvitationStatus.Pending);

    private IQueryable<ProjectInvitation> ResponsesFor(string userId)
    {
        var projects = new ProjectAuthorization(db, currentUser).AccessibleProjects();
        return db.ProjectInvitations.Where(item => item.InvitedById == userId && item.InviteeId != userId &&
            (item.Status == InvitationStatus.Accepted || item.Status == InvitationStatus.Rejected) &&
            projects.Any(project => project.Id == item.ProjectId));
    }

    public IReadOnlyList<InboxNotificationViewModel> Read()
    {
        if (currentUser.UserId is not { } userId) return [];
        var incoming = IncomingFor(userId).Select(item => new InboxNotificationViewModel(
            item.Id, item.Id, item.Project.Code, item.Project.Name,
            item.InvitedBy.DisplayName ?? item.InvitedBy.UserName ?? "Kullanıcı", "Sizi projeye davet etti.",
            item.CreatedAtUtc, db.UserTokens.Any(token => token.UserId == userId &&
                token.LoginProvider == IncomingProvider && token.Name == item.Id.ToString()), Incoming));
        var responses = ResponsesFor(userId).Select(item => new InboxNotificationViewModel(
            item.Id, item.ProjectId, item.Project.Code, item.Project.Name,
            item.Invitee.DisplayName ?? item.Invitee.UserName ?? "Kullanıcı",
            item.Status == InvitationStatus.Accepted ? "Proje davetinizi kabul etti." : "Proje davetinizi reddetti.",
            item.RespondedAtUtc ?? item.CreatedAtUtc, db.UserTokens.Any(token => token.UserId == userId &&
                token.LoginProvider == ResponseProvider && token.Name == item.Id.ToString()), Response));
        return incoming.ToList().Concat(responses.ToList()).ToList();
    }

    public int Unread()
    {
        if (currentUser.UserId is not { } userId) return 0;
        return Unread(IncomingFor(userId), userId, IncomingProvider)
            .Concat(Unread(ResponsesFor(userId), userId, ResponseProvider)).Count();
    }

    private IQueryable<Guid> Unread(IQueryable<ProjectInvitation> source, string userId, string provider) =>
        source.Where(item => !db.UserTokens.Any(token => token.UserId == userId &&
            token.LoginProvider == provider && token.Name == item.Id.ToString())).Select(item => item.Id);

    public bool MarkRead(Guid id, string source)
    {
        if (currentUser.UserId is not { } userId) return false;
        var allowed = source switch
        {
            Incoming => IncomingFor(userId),
            Response => ResponsesFor(userId),
            _ => null
        };
        if (allowed is null || !allowed.Any(item => item.Id == id)) return false;
        var provider = source == Incoming ? IncomingProvider : ResponseProvider;
        // The Identity token key makes repeated or concurrent acknowledgments idempotent.
        db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO "AspNetUserTokens" ("UserId", "LoginProvider", "Name", "Value")
            VALUES ({userId}, {provider}, {id.ToString()}, {"read"})
            ON CONFLICT ("UserId", "LoginProvider", "Name") DO NOTHING
            """);
        return true;
    }
}
