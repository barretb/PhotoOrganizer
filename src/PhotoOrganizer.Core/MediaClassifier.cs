using System.Collections.Frozen;

namespace PhotoOrganizer.Core;

public static class MediaClassifier
{
	private static readonly FrozenSet<string> _photoExtensions = new[]
	{
		".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tiff", ".tif",
		".heic", ".heif", ".webp", ".cr2", ".nef", ".arw", ".dng", ".orf", ".rw2",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	private static readonly FrozenSet<string> _videoExtensions = new[]
	{
		".mp4", ".mov", ".avi", ".mkv", ".wmv", ".m4v",
		".mpg", ".mpeg", ".3gp", ".webm", ".mts", ".m2ts",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	private static readonly FrozenSet<string> _sidecarExtensions = new[]
	{
		".xmp", ".aae", ".thm", ".lrv",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	/// <summary>Companion files that should travel with a same-named photo or video.</summary>
	public static bool IsSidecar(string path)
	{
		return _sidecarExtensions.Contains(Path.GetExtension(path));
	}

	internal static string? CompanionKey(string path)
	{
		return Classify(path) != MediaCategory.Unknown || IsSidecar(path)
			? Path.ChangeExtension(path, null)
			: null;
	}

	public static MediaCategory Classify(string path)
	{
		var extension = Path.GetExtension(path);

		if (_photoExtensions.Contains(extension))
		{
			return MediaCategory.Photo;
		}

		if (_videoExtensions.Contains(extension))
		{
			return MediaCategory.Video;
		}

		return MediaCategory.Unknown;
	}
}
