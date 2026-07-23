namespace PhotoOrganizer.Core;

/// <summary>MaxDegreeOfParallelism of null uses the processor count.</summary>
public sealed record OrganizeOptions(string SourcePath, bool Recurse, bool DryRun, int? MaxDegreeOfParallelism = null);
