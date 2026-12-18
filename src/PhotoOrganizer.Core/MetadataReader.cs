using MetadataExtractor;
using MetadataExtractor.Formats.Avi;
using MetadataExtractor.Formats.Bmp;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Gif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.QuickTime;
using MetadataDirectory = MetadataExtractor.Directory;

namespace PhotoOrganizer.Core;

public sealed class MetadataReader : IMetadataReader
{
	public MediaMetadata Read(string path, MediaCategory category)
	{
		IReadOnlyList<MetadataDirectory> directories;

		try
		{
			directories = ImageMetadataReader.ReadMetadata(path);
		}
		catch
		{
			return MediaMetadata.Empty;
		}

		return category == MediaCategory.Video ? ReadVideo(directories) : ReadPhoto(directories);
	}

	private static MediaMetadata ReadPhoto(IReadOnlyList<MetadataDirectory> directories)
	{
		DateTime? takenAt = null;

		foreach (var exif in directories.OfType<ExifSubIfdDirectory>())
		{
			if (exif.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var original))
			{
				takenAt = original;
				break;
			}
		}

		if (takenAt is null)
		{
			foreach (var ifd0 in directories.OfType<ExifIfd0Directory>())
			{
				if (ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var modified))
				{
					takenAt = modified;
					break;
				}
			}
		}

		var (width, height) = GetPhotoDimensions(directories);

		return new MediaMetadata(takenAt, width, height, null);
	}

	private static MediaMetadata ReadVideo(IReadOnlyList<MetadataDirectory> directories)
	{
		DateTime? createdAt = null;
		TimeSpan? duration = null;
		int? width = null;
		int? height = null;

		foreach (var header in directories.OfType<QuickTimeMovieHeaderDirectory>())
		{
			// A zero creation field decodes as the QuickTime epoch. Let the
			// normal filename and filesystem fallbacks handle undated recordings.
			if (createdAt is null && header.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var created)
				&& created != new DateTime(1904, 1, 1))
			{
				createdAt = created;
			}

			duration ??= GetQuickTimeDuration(header);
		}

		foreach (var track in directories.OfType<QuickTimeTrackHeaderDirectory>())
		{
			if (track.TryGetInt32(QuickTimeTrackHeaderDirectory.TagWidth, out var trackWidth)
				&& track.TryGetInt32(QuickTimeTrackHeaderDirectory.TagHeight, out var trackHeight)
				&& trackWidth > 0 && trackHeight > 0)
			{
				width = trackWidth;
				height = trackHeight;
				break;
			}
		}

		foreach (var avi in directories.OfType<AviDirectory>())
		{
			if (width is null
				&& avi.TryGetInt32(AviDirectory.TagWidth, out var aviWidth)
				&& avi.TryGetInt32(AviDirectory.TagHeight, out var aviHeight))
			{
				width = aviWidth;
				height = aviHeight;
			}

			if (duration is null && avi.GetObject(AviDirectory.TagDuration) is TimeSpan aviDuration)
			{
				duration = aviDuration;
			}

			if (createdAt is null && avi.TryGetDateTime(AviDirectory.TagDateTimeOriginal, out var aviCreated))
			{
				createdAt = aviCreated;
			}
		}

		return new MediaMetadata(createdAt, width, height, duration);
	}

	private static TimeSpan? GetQuickTimeDuration(QuickTimeMovieHeaderDirectory header)
	{
		return header.GetObject(QuickTimeMovieHeaderDirectory.TagDuration) switch
		{
			TimeSpan timeSpan => timeSpan,
			long ticks when header.TryGetInt64(QuickTimeMovieHeaderDirectory.TagTimeScale, out var scale) && scale > 0
				=> TimeSpan.FromSeconds((double)ticks / scale),
			_ => null,
		};
	}

	private static (int? Width, int? Height) GetPhotoDimensions(IReadOnlyList<MetadataDirectory> directories)
	{
		foreach (var directory in directories)
		{
			(int Width, int Height)? tags = directory switch
			{
				JpegDirectory => (JpegDirectory.TagImageWidth, JpegDirectory.TagImageHeight),
				PngDirectory => (PngDirectory.TagImageWidth, PngDirectory.TagImageHeight),
				GifHeaderDirectory => (GifHeaderDirectory.TagImageWidth, GifHeaderDirectory.TagImageHeight),
				BmpHeaderDirectory => (BmpHeaderDirectory.TagImageWidth, BmpHeaderDirectory.TagImageHeight),
				ExifSubIfdDirectory => (ExifDirectoryBase.TagExifImageWidth, ExifDirectoryBase.TagExifImageHeight),
				ExifIfd0Directory => (ExifDirectoryBase.TagImageWidth, ExifDirectoryBase.TagImageHeight),
				_ => null,
			};

			if (tags is { } tagPair
				&& directory.TryGetInt32(tagPair.Width, out var width)
				&& directory.TryGetInt32(tagPair.Height, out var height))
			{
				return (width, height);
			}
		}

		return (null, null);
	}
}
