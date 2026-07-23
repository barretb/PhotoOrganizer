namespace PhotoOrganizer.Core;

/// <summary>One recorded mutation. Action is one of the <see cref="Manifest"/> action constants.</summary>
public sealed record ManifestEntry(string Action, string Source, string? Destination);
