using Microsoft.EntityFrameworkCore;
using WorkFlow.Mvc.Data;
using WorkFlow.Mvc.Exceptions;
using WorkFlow.Mvc.Interfaces;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Services;

public sealed class ProjectAuthorization(WorkFlowDbContext db, ICurrentUser? currentUser)
{
    public IQueryable<Project> AccessibleProjects()
    {
        var userId = currentUser?.UserId;
        return db.Projects.Where(project => userId != null && project.OwnerId != null &&
            (project.OwnerId == userId || project.Members.Any(member => member.UserId == userId && member.Role != ProjectRole.Owner)));
    }

    public IQueryable<TaskItem> AccessibleTasks()
    {
        var projects = AccessibleProjects();
        return db.Tasks.Where(task => task.OwnerId != null && projects.Any(project => project.Id == task.ProjectId));
    }

    public ProjectPermissions Permissions(Project project)
    {
        var userId = currentUser?.UserId;
        if (userId is null || project.OwnerId is null) return new();
        var role = project.OwnerId == userId ? ProjectRole.Owner :
            db.ProjectMembers.AsNoTracking().Where(member => member.ProjectId == project.Id && member.UserId == userId)
                .Select(member => (ProjectRole?)member.Role).SingleOrDefault();
        if (project.OwnerId != userId && role == ProjectRole.Owner) role = null;
        return project.Permissions = new ProjectPermissions(role, project.IsArchived);
    }

    public void PopulatePermissions(IEnumerable<Project> source)
    {
        var projects = source.DistinctBy(project => project.Id).ToList();
        var userId = currentUser?.UserId;
        var memberProjectIds = projects.Where(project => project.OwnerId != null && project.OwnerId != userId)
            .Select(project => project.Id).ToArray();
        var roles = userId is null || memberProjectIds.Length == 0 ? new Dictionary<Guid, ProjectRole>() :
            db.ProjectMembers.AsNoTracking().Where(member => member.UserId == userId && memberProjectIds.Contains(member.ProjectId))
                .ToDictionary(member => member.ProjectId, member => member.Role);
        foreach (var project in projects)
        {
            ProjectRole? role = null;
            if (userId is not null && project.OwnerId is not null)
                role = project.OwnerId == userId ? ProjectRole.Owner :
                    roles.TryGetValue(project.Id, out var acceptedRole) && acceptedRole != ProjectRole.Owner ? acceptedRole : null;
            project.Permissions = new ProjectPermissions(role, project.IsArchived);
        }
    }

    public Project? Lock(Guid projectId)
    {
        var project = db.Projects.FromSqlInterpolated($"SELECT * FROM \"Projects\" WHERE \"Id\"={projectId} FOR UPDATE")
            .AsEnumerable().SingleOrDefault();
        if (project is null) return null;
        db.Entry(project).Reload();
        return Permissions(project).CanView ? project : null;
    }

    public void ValidateAssignee(Guid projectId, string? assigneeId)
    {
        if (string.IsNullOrEmpty(assigneeId)) return;
        if (!db.ProjectMembers.Any(member => member.ProjectId == projectId && member.UserId == assigneeId))
            throw new GecersizGorevException("Görev yalnızca kabul edilmiş proje üyelerine atanabilir.");
    }
}
