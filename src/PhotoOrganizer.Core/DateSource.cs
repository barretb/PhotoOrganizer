namespace PhotoOrganizer.Core;

/// <summary>Ordered by reliability: metadata beats a filename date beats file dates.</summary>
public enum DateSource
{
	Metadata,
	Filename,
	FileSystem,
}
