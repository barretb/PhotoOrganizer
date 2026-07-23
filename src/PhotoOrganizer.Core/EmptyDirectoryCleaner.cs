namespace PhotoOrganizer.Core;

public sealed class EmptyDirectoryCleaner(IFileSystem fileSystem)
{
	private readonly IFileSystem _fileSystem = fileSystem;

	/// <summary>
	/// Removes directories under <paramref name="root"/> (never the root itself) that
	/// contain no files and no surviving subdirectories. Deepest directories are
	/// processed first so parents emptied by the sweep are removed too.
	/// </summary>
	public IReadOnlyList<string> RemoveEmptyDirectories(string root, CancellationToken cancellationToken)
	{
		var removed = new List<string>();
		var removedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var directoriesDeepestFirst = _fileSystem.EnumerateDirectories(root, true)
			.OrderByDescending(d => d.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar));

		foreach (var directory in directoriesDeepestFirst)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (_fileSystem.EnumerateFiles(directory, false).Any())
			{
				continue;
			}

			if (_fileSystem.EnumerateDirectories(directory, false).Any(d => !removedSet.Contains(d)))
			{
				continue;
			}

			try
			{
				_fileSystem.DeleteDirectory(directory);
				removed.Add(directory);
				removedSet.Add(directory);
			}
			catch
			{
				// A directory that cannot be deleted is left in place; the sweep continues.
			}
		}

		return removed;
	}
}
