namespace WorkFlow.Mvc.Models;

public enum InvitationStatus { Pending, Accepted, Rejected, Cancelled }

public sealed class ProjectInvitation
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public bool CanViewProject { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public bool CanRespond { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Project Project { get; set; } = null!;
    public string InviteeId { get; set; } = string.Empty;
    public ApplicationUser Invitee { get; set; } = null!;
    public string InvitedById { get; set; } = string.Empty;
    public ApplicationUser InvitedBy { get; set; } = null!;
    public ProjectRole Role { get; set; } = ProjectRole.Member;
    public InvitationStatus Status { get; set; } = InvitationStatus.Pending;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? RespondedAtUtc { get; set; }
}
