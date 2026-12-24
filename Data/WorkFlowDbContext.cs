using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Data;

public class WorkFlowDbContext(DbContextOptions<WorkFlowDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<Subtask> Subtasks => Set<Subtask>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<ProjectInvitation> ProjectInvitations => Set<ProjectInvitation>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskActivity> TaskActivities => Set<TaskActivity>();
    public DbSet<TaskFollower> TaskFollowers => Set<TaskFollower>();
    public DbSet<TaskAttachment> TaskAttachments => Set<TaskAttachment>();
    public DbSet<TaskNotification> TaskNotifications => Set<TaskNotification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Subtask>(item =>
        {
            item.HasOne<TaskItem>().WithMany().HasForeignKey(row => row.TaskId).OnDelete(DeleteBehavior.Cascade);
            item.Property(row => row.Title).HasMaxLength(120).IsRequired();
            item.Property(row => row.Version).IsConcurrencyToken();
        });
        modelBuilder.HasSequence<long>("TaskCodeSequence").StartsAt(1).IncrementsBy(1);
        modelBuilder.Entity<ApplicationUser>().Property(user => user.DisplayName).HasMaxLength(80);
        modelBuilder.Entity<ApplicationUser>().Property(user => user.AboutMe).HasMaxLength(240);
        modelBuilder.Entity<Project>(project =>
        {
            project.HasKey(item => item.Id);
            project.Property(item => item.Id).ValueGeneratedNever();
            project.Property(item => item.Name).HasMaxLength(120).IsRequired();
            project.Property(item => item.Description).HasMaxLength(1000).IsRequired();
            project.Property(item => item.Code).HasMaxLength(32).IsRequired();
            project.Property(item => item.TaskCodePrefix).HasMaxLength(32).IsRequired();
            project.Property(item => item.Color).HasMaxLength(7).IsRequired();
            project.Property(item => item.Icon).HasMaxLength(24).IsRequired();
            project.HasIndex(item => item.Code).IsUnique().HasFilter("\"Code\" <> 'WF'");
            project.ToTable(table => table.HasCheckConstraint("CK_Projects_Code",
                "\"Code\" = upper(\"Code\") AND (\"Code\" <> 'WF' OR (\"IsDefault\" AND \"OwnerId\" IS NOT NULL))"));
            project.HasIndex(item => item.TaskCodePrefix).IsUnique().HasFilter("NOT \"IsDefault\"");
            project.HasIndex(item => item.OwnerId).IsUnique().HasFilter("\"IsDefault\" AND \"OwnerId\" IS NOT NULL");
            project.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ProjectMember>(member =>
        {
            member.HasKey(item => new { item.ProjectId, item.UserId });
            member.HasOne(item => item.Project).WithMany(item => item.Members).HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Restrict);
            member.HasOne(item => item.User).WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);
            member.ToTable(table => table.HasCheckConstraint("CK_ProjectMembers_Role", "\"Role\" BETWEEN 0 AND 3"));
        });
        modelBuilder.Entity<ProjectInvitation>(invitation =>
        {
            invitation.HasKey(item => item.Id);
            invitation.Property(item => item.Id).ValueGeneratedNever();
            invitation.HasOne(item => item.Project).WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Restrict);
            invitation.HasOne(item => item.Invitee).WithMany().HasForeignKey(item => item.InviteeId).OnDelete(DeleteBehavior.Restrict);
            invitation.HasOne(item => item.InvitedBy).WithMany().HasForeignKey(item => item.InvitedById).OnDelete(DeleteBehavior.Restrict);
            invitation.HasIndex(item => new { item.ProjectId, item.InviteeId }).IsUnique().HasFilter("\"Status\" = 0");
            invitation.ToTable(table =>
            {
                table.HasCheckConstraint("CK_ProjectInvitations_Status", "\"Status\" BETWEEN 0 AND 3");
                table.HasCheckConstraint("CK_ProjectInvitations_Role", "\"Role\" BETWEEN 1 AND 3");
            });
        });
        modelBuilder.Entity<TaskItem>(task =>
        {
            task.HasKey(item => item.Id);
            task.Ignore(item => item.Code);
            task.Property(item => item.CodeNumber).HasDefaultValueSql("nextval('\"TaskCodeSequence\"')").ValueGeneratedOnAdd();
            task.HasIndex(item => new { item.ProjectId, item.CodeNumber }).IsUnique();
            task.HasIndex(item => new { item.TaskCodePrefix, item.CodeNumber }).IsUnique();
            task.Property(item => item.TaskCodePrefix).HasMaxLength(32).IsRequired();
            task.HasOne(item => item.Project).WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Restrict);
            task.HasOne(item => item.Assignee).WithMany().HasForeignKey(item => item.AssigneeId).OnDelete(DeleteBehavior.Restrict);
            task.Property(item => item.Id).ValueGeneratedNever();
            task.Property(item => item.Title).IsRequired().HasMaxLength(120);
            task.Property(item => item.Version).HasDefaultValue(Guid.Empty).IsConcurrencyToken();
            task.Property(item => item.Description).IsRequired().HasMaxLength(1000);
            task.Property(item => item.Priority).HasConversion<int>().IsRequired();
            task.Property(item => item.Kind).HasConversion<int>().HasDefaultValue(WorkFlow.Mvc.Enums.TaskKind.Task);
            task.ToTable(table => table.HasCheckConstraint("CK_Tasks_Kind", "\"Kind\" BETWEEN 0 AND 3"));
            task.Property(item => item.Status).HasConversion<int>().IsRequired();
            task.Property(item => item.CreatedDate).HasColumnType("timestamp with time zone").IsRequired();
            task.Property(item => item.DueDate).HasColumnType("timestamp with time zone");
            task.HasOne(item => item.Creator).WithMany().HasForeignKey(item => item.OwnerId).OnDelete(DeleteBehavior.Restrict);
            task.HasIndex(item => item.OwnerId);
        });
        modelBuilder.Entity<TaskComment>(comment =>
        {
            comment.HasOne<TaskItem>().WithMany().HasForeignKey(item => item.TaskId).OnDelete(DeleteBehavior.Cascade);
            comment.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.AuthorId).OnDelete(DeleteBehavior.Restrict);
            comment.HasIndex(item => new { item.TaskId, item.CreatedAtUtc });
            comment.Property(item => item.Body).HasMaxLength(4000);
            comment.Property(item => item.Version).IsConcurrencyToken();
        });
        modelBuilder.Entity<TaskActivity>(activity =>
        {
            activity.HasOne<TaskItem>().WithMany().HasForeignKey(item => item.TaskId).OnDelete(DeleteBehavior.Cascade);
            activity.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.ActorId).OnDelete(DeleteBehavior.Restrict);
            activity.HasIndex(item => new { item.TaskId, item.CreatedAtUtc });
            activity.Property(item => item.Action).HasMaxLength(48);
            activity.Property(item => item.Field).HasMaxLength(32);
            activity.Property(item => item.PreviousValue).HasMaxLength(1000);
            activity.Property(item => item.NewValue).HasMaxLength(1000);
        });
        modelBuilder.Entity<TaskFollower>(follower =>
        {
            follower.HasKey(item => new { item.TaskId, item.UserId });
            follower.HasOne<TaskItem>().WithMany().HasForeignKey(item => item.TaskId).OnDelete(DeleteBehavior.Cascade);
            follower.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<TaskAttachment>(attachment =>
        {
            attachment.HasOne<TaskItem>().WithMany().HasForeignKey(item => item.TaskId).OnDelete(DeleteBehavior.Cascade);
            attachment.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UploaderId).OnDelete(DeleteBehavior.Restrict);
            attachment.Property(item => item.Name).HasMaxLength(160);
            attachment.Property(item => item.ContentType).HasMaxLength(32);
            attachment.ToTable(table => table.HasCheckConstraint("CK_TaskAttachments_Length",
                "\"Length\" BETWEEN 1 AND 5242880 AND octet_length(\"Data\") = \"Length\""));
        });
        modelBuilder.Entity<TaskNotification>(notification =>
        {
            notification.HasOne<TaskItem>().WithMany().HasForeignKey(item => item.TaskId).OnDelete(DeleteBehavior.Cascade);
            notification.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Restrict);
            notification.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.ActorId).OnDelete(DeleteBehavior.Restrict);
            notification.HasIndex(item => new { item.UserId, item.CreatedAtUtc });
        });
    }
}
