namespace PhotoOrganizer.Core;

public sealed class DateResolver(IMetadataReader metadataReader, IFileSystem fileSystem)
{
	private readonly IMetadataReader _metadataReader = metadataReader;
	private readonly IFileSystem _fileSystem = fileSystem;

	public DateTime Resolve(string path, MediaCategory category)
	{
		return ResolveWithSource(path, category).Date;
	}

	public DateResolution ResolveWithSource(string path, MediaCategory category)
	{
		DateTime? takenAt = null;

		try
		{
			takenAt = _metadataReader.Read(path, category).TakenAt;
		}
		catch
		{
			// Unreadable metadata falls back to the filename, then file dates.
		}

		if (takenAt is { } date)
		{
			return new DateResolution(date, DateSource.Metadata);
		}

		if (FilenameDateParser.TryParse(Path.GetFileNameWithoutExtension(path)) is { } filenameDate)
		{
			return new DateResolution(filenameDate, DateSource.Filename);
		}

		var creation = _fileSystem.GetCreationTime(path);
		var lastWrite = _fileSystem.GetLastWriteTime(path);

		return new DateResolution(creation <= lastWrite ? creation : lastWrite, DateSource.FileSystem);
	}
}
