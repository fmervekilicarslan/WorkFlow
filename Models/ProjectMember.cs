namespace WorkFlow.Mvc.Models;

public enum ProjectRole { Owner, Admin, Member, Viewer }

public class ProjectMember
{
    public Guid ProjectId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Project Project { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public ApplicationUser User { get; set; } = null!;
    public ProjectRole Role { get; set; } = ProjectRole.Member;
}
