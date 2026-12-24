namespace WorkFlow.Mvc.Models;

public class Project
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public ProjectPermissions Permissions { get; set; } = new();
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string TaskCodePrefix { get; set; } = string.Empty;
    public string Color { get; set; } = "#7864D9";
    public string Icon { get; set; } = "folder";
    public string? OwnerId { get; set; }
    public bool IsArchived { get; set; }
    public bool IsDefault { get; set; }
    public long NextTaskNumber { get; set; } = 1;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public ICollection<ProjectMember> Members { get; set; } = new List<ProjectMember>();

    public Project() { }

    public Project(string name)
    {
        Name = name;
    }
}
