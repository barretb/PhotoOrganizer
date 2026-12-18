namespace PhotoOrganizer.Core;

/// <summary>
/// A progress signal from a pass. Total is null while the total is not yet known
/// (e.g. during enumeration). Warning carries a human-readable message about an
/// abnormally slow file. Callbacks may fire from parallel workers.
/// </summary>
public sealed record ProgressUpdate(
	ProgressPhase Phase,
	int Processed,
	int? Total,
	string? CurrentPath = null,
	string? Warning = null,
	bool Failed = false);
