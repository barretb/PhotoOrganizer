namespace PhotoOrganizer.Core;

/// <summary>
/// BatchLimitReached is true when enumeration stopped at OrganizeOptions.BatchSize
/// while at least one more candidate file remained unprocessed.
/// </summary>
public sealed record OrganizeResult(IReadOnlyList<FileAction> Actions, bool BatchLimitReached, int ExcludedCount = 0);
