namespace PhotoOrganizer.Core;

public sealed record FileAction(
	string SourcePath,
	string? DestinationPath,
	FileActionType Type,
	MediaCategory Category,
	string? Error = null);
