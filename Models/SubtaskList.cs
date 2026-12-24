namespace WorkFlow.Mvc.Models;

public sealed record SubtaskList(TaskItem Task, IReadOnlyList<Subtask> Rows, Guid? ProjectId = null);
