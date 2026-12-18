namespace PhotoOrganizer.Core;

/// <summary>
/// BatchLimitReached is true when a batch leaves a file or companion group for the next run.
/// </summary>
public sealed record OrganizeResult(IReadOnlyList<FileAction> Actions, bool BatchLimitReached, int ExcludedCount = 0);
