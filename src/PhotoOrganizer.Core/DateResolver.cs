namespace PhotoOrganizer.Core;

public sealed class DateResolver(IMetadataReader metadataReader, IFileSystem fileSystem)
{
	private readonly IMetadataReader _metadataReader = metadataReader;
	private readonly IFileSystem _fileSystem = fileSystem;

	public DateTime Resolve(string path, MediaCategory category)
	{
		DateTime? takenAt = null;

		try
		{
			takenAt = _metadataReader.Read(path, category).TakenAt;
		}
		catch
		{
			// Unreadable metadata falls back to file dates.
		}

		if (takenAt is { } date)
		{
			return date;
		}

		if (FilenameDateParser.TryParse(Path.GetFileNameWithoutExtension(path)) is { } filenameDate)
		{
			return filenameDate;
		}

		var creation = _fileSystem.GetCreationTime(path);
		var lastWrite = _fileSystem.GetLastWriteTime(path);

		return creation <= lastWrite ? creation : lastWrite;
	}
}
