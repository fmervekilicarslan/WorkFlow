using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Interfaces;

public interface IProjectService
{
    List<Project> GetProjects();
    Project? GetProject(Guid id);
    Project Create(string name, string? description, string code, string color, string icon);
    bool Update(Guid id, string name, string? description, string code, string color, string icon);
    bool SetArchived(Guid id, bool archived);
    Project GetOrCreateDefault();
}
