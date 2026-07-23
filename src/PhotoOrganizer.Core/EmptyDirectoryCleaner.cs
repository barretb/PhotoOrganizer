namespace PhotoOrganizer.Core;

public sealed class EmptyDirectoryCleaner(IFileSystem fileSystem)
{
	private readonly IFileSystem _fileSystem = fileSystem;

	/// <summary>
	/// Removes directories under <paramref name="root"/> (never the root itself) that
	/// contain no files and no surviving subdirectories. Deepest directories are
	/// processed first so parents emptied by the sweep are removed too.
	/// </summary>
	public IReadOnlyList<string> RemoveEmptyDirectories(string root, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		return Sweep(root, departingFiles: null, delete: true, onProgress, cancellationToken);
	}

	/// <summary>
	/// Predicts which directories under <paramref name="root"/> would be removed by
	/// <see cref="RemoveEmptyDirectories"/> once every file in
	/// <paramref name="departingFiles"/> has been moved away. Deletes nothing.
	/// </summary>
	public IReadOnlyList<string> PredictEmptyDirectories(string root, IReadOnlySet<string> departingFiles, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		return Sweep(root, departingFiles, delete: false, onProgress, cancellationToken);
	}

	private List<string> Sweep(string root, IReadOnlySet<string>? departingFiles, bool delete, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		var swept = new List<string>();
		var sweptSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var directoriesDeepestFirst = _fileSystem.EnumerateDirectories(root, true)
			.OrderByDescending(d => d.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar))
			.ToList();
		var processed = 0;

		foreach (var directory in directoriesDeepestFirst)
		{
			cancellationToken.ThrowIfCancellationRequested();
			processed++;
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.ScanningDirectories, processed, directoriesDeepestFirst.Count, directory));

			if (_fileSystem.EnumerateFiles(directory, false).Any(f => departingFiles is null || !departingFiles.Contains(f)))
			{
				continue;
			}

			if (_fileSystem.EnumerateDirectories(directory, false).Any(d => !sweptSet.Contains(d)))
			{
				continue;
			}

			try
			{
				if (delete)
				{
					_fileSystem.DeleteDirectory(directory);
				}

				swept.Add(directory);
				sweptSet.Add(directory);
			}
			catch
			{
				// A directory that cannot be deleted is left in place; the sweep continues.
			}
		}

		return swept;
	}
}
