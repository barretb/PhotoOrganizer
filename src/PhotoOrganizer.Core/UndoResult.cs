namespace PhotoOrganizer.Core;

public sealed record UndoResult(ManifestEntry Entry, bool Success, string? Reason = null);
