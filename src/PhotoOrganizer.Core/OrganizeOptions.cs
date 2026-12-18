namespace PhotoOrganizer.Core;

/// <summary>
/// MaxDegreeOfParallelism of null uses the processor count. SlowFileThreshold of
/// null uses <see cref="OrganizeService.DefaultSlowFileThreshold"/>; files whose
/// metadata read exceeds it produce a progress warning.
/// </summary>
public sealed record OrganizeOptions(
	string SourcePath,
	bool Recurse,
	bool DryRun,
	int? MaxDegreeOfParallelism = null,
	TimeSpan? SlowFileThreshold = null,
	bool ReprocessOrganized = false,
	int? BatchSize = null,
	IReadOnlyList<string>? ExcludePatterns = null,
	long? MinFileSizeBytes = null,
	string? ActiveLog = null);
