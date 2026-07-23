using System.Collections.Frozen;

namespace PhotoOrganizer.Core;

public static class MediaClassifier
{
	private static readonly FrozenSet<string> PhotoExtensions = new[]
	{
		".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tiff", ".tif",
		".heic", ".heif", ".webp", ".cr2", ".nef", ".arw", ".dng", ".orf", ".rw2",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	private static readonly FrozenSet<string> VideoExtensions = new[]
	{
		".mp4", ".mov", ".avi", ".mkv", ".wmv", ".m4v",
		".mpg", ".mpeg", ".3gp", ".webm", ".mts", ".m2ts",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	public static MediaCategory Classify(string path)
	{
		var extension = Path.GetExtension(path);

		if (PhotoExtensions.Contains(extension))
		{
			return MediaCategory.Photo;
		}

		if (VideoExtensions.Contains(extension))
		{
			return MediaCategory.Video;
		}

		return MediaCategory.Unknown;
	}
}
