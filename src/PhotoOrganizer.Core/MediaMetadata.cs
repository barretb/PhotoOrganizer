namespace PhotoOrganizer.Core;

public sealed record MediaMetadata(DateTime? TakenAt, int? Width, int? Height, TimeSpan? Duration)
{
	public static readonly MediaMetadata Empty = new(null, null, null, null);
}
