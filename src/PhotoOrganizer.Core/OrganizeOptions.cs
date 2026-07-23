namespace PhotoOrganizer.Core;

public sealed record OrganizeOptions(string SourcePath, bool Recurse, bool DryRun);
