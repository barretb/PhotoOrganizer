namespace PhotoOrganizer.Core;

public sealed class OrganizeService(IFileSystem fileSystem, IMetadataReader metadataReader)
{
	public const string PhotosFolderName = "Photos";
	public const string VideosFolderName = "Videos";
	public const string OtherFolderName = "Other";

	private readonly IFileSystem _fileSystem = fileSystem;
	private readonly DateResolver _dateResolver = new(metadataReader, fileSystem);

	public IReadOnlyList<FileAction> Organize(OrganizeOptions options, Action<string>? onFile, CancellationToken cancellationToken)
	{
		var photosRoot = Path.Combine(options.SourcePath, PhotosFolderName);
		var videosRoot = Path.Combine(options.SourcePath, VideosFolderName);
		var otherRoot = Path.Combine(options.SourcePath, OtherFolderName);
		var results = new List<FileAction>();
		var plannedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (var file in _fileSystem.EnumerateFiles(options.SourcePath, options.Recurse))
		{
			cancellationToken.ThrowIfCancellationRequested();
			onFile?.Invoke(file);

			var category = MediaClassifier.Classify(file);

			if (IsUnder(file, photosRoot) || IsUnder(file, videosRoot) || IsUnder(file, otherRoot))
			{
				results.Add(new FileAction(file, null, FileActionType.Skipped, category));
				continue;
			}

			try
			{
				var desired = category == MediaCategory.Unknown
					? Path.Combine(otherRoot, Path.GetFileName(file))
					: BuildDatedPath(file, category, category == MediaCategory.Photo ? photosRoot : videosRoot);

				var destination = UniqueNameGenerator.MakeUnique(
					desired,
					p => plannedDestinations.Contains(p) || _fileSystem.FileExists(p));

				plannedDestinations.Add(destination);

				if (!options.DryRun)
				{
					_fileSystem.CreateDirectory(Path.GetDirectoryName(destination)!);
					_fileSystem.MoveFile(file, destination);
				}

				var type = string.Equals(destination, desired, StringComparison.OrdinalIgnoreCase)
					? FileActionType.Moved
					: FileActionType.MovedRenamed;

				results.Add(new FileAction(file, destination, type, category));
			}
			catch (Exception ex)
			{
				results.Add(new FileAction(file, null, FileActionType.Failed, category, ex.Message));
			}
		}

		return results;
	}

	private string BuildDatedPath(string file, MediaCategory category, string categoryRoot)
	{
		var date = _dateResolver.Resolve(file, category);

		return Path.Combine(
			categoryRoot,
			date.Year.ToString("D4"),
			date.Month.ToString("D2"),
			Path.GetFileName(file));
	}

	private static bool IsUnder(string path, string root)
	{
		return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
			|| path.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}
}
