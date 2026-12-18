namespace PhotoOrganizer.Core;

public sealed class EmptyDirectoryCleaner(IFileSystem fileSystem, ExcludeFilter? filter = null, RunManifest? manifest = null)
{
	private readonly IFileSystem _fileSystem = fileSystem;

	/// <summary>
	/// Removes directories under <paramref name="root"/> (never the root itself) that
	/// contain no files and no surviving subdirectories. Deepest directories are
	/// processed first so parents emptied by the sweep are removed too.
	/// </summary>
	public IReadOnlyList<string> RemoveEmptyDirectories(string root, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		return Sweep(root, departingFiles: null, receiving: null, delete: true, onProgress, cancellationToken);
	}

	/// <summary>
	/// Predicts which directories under <paramref name="root"/> would be removed by
	/// <see cref="RemoveEmptyDirectories"/> once every file in
	/// <paramref name="departingFiles"/> has been moved away. Deletes nothing.
	/// </summary>
	public IReadOnlyList<string> PredictEmptyDirectories(string root, IReadOnlySet<string> departingFiles, Action<ProgressUpdate>? onProgress,
		CancellationToken cancellationToken, IEnumerable<string>? arrivingFiles = null)
	{
		var receiving = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in arrivingFiles ?? [])
		{
			var parent = Path.GetDirectoryName(file);
			while (parent is not null && receiving.Add(parent))
			{
				parent = Path.GetDirectoryName(parent);
			}
		}

		return Sweep(root, departingFiles, receiving, delete: false, onProgress, cancellationToken);
	}

	private List<string> Sweep(string root, IReadOnlySet<string>? departingFiles, HashSet<string>? receiving, bool delete, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		var swept = new List<string>();
		var sweptSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var state = Path.Combine(root, OrganizeService.StateFolderName);
		var directoriesDeepestFirst = _fileSystem.EnumerateDirectories(root, true)
			.Where(d => !d.Equals(state, StringComparison.OrdinalIgnoreCase)
				&& !d.StartsWith(state + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
				&& filter?.MatchesPath(d, root) != true && receiving?.Contains(d) != true)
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

			if (_fileSystem.EnumerateDirectories(directory, false, includeLinks: true).Any(d => !sweptSet.Contains(d)))
			{
				continue;
			}

			if (delete)
			{
				manifest?.Prepare();
				try
				{
					_fileSystem.DeleteDirectory(directory);
				}
				catch (Exception ex)
				{
					onProgress?.Invoke(new ProgressUpdate(ProgressPhase.ScanningDirectories, processed,
						directoriesDeepestFirst.Count, directory, $"Could not remove {directory}: {ex.Message}", Failed: true));
					continue;
				}

				manifest?.Record(new ManifestEntry(Manifest.RemoveDirectoryAction, directory, null));
			}

			swept.Add(directory);
			sweptSet.Add(directory);
		}

		return swept;
	}
}
