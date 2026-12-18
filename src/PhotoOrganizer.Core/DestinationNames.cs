namespace PhotoOrganizer.Core;

/// <summary>
/// Reserve media stems as well as full paths so unrelated files cannot acquire
/// a sidecar or become a new pair when they land in the same folder.
/// </summary>
internal sealed class DestinationNames(IFileSystem fileSystem, IReadOnlySet<string>? departing = null)
{
	private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _stems = new(StringComparer.OrdinalIgnoreCase);

	public void Reserve(string path)
	{
		_paths.Add(path);
		if (MediaClassifier.CompanionKey(path) is { } stem)
		{
			_stems.Add(stem);
		}
	}

	public bool Occupied(string path, string? source = null)
	{
		if (string.Equals(path, source, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		if (_paths.Contains(path) || (departing?.Contains(path) != true
			&& (fileSystem.FileExists(path) || fileSystem.DirectoryExists(path))))
		{
			return true;
		}

		if (MediaClassifier.CompanionKey(path) is not { } stem)
		{
			return false;
		}

		var directory = Path.GetDirectoryName(path)!;
		if (_directories.Add(directory) && fileSystem.DirectoryExists(directory))
		{
			foreach (var existing in fileSystem.EnumerateFiles(directory, false))
			{
				if (departing?.Contains(existing) != true && MediaClassifier.CompanionKey(existing) is { } existingStem)
				{
					_stems.Add(existingStem);
				}
			}
		}

		return _stems.Contains(stem);
	}
}
