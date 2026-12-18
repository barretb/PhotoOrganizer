namespace PhotoOrganizer.Core;

/// <summary>
/// Reverses a recorded run by replaying its manifest backwards: moved files return
/// to their original locations and removed directories are recreated. Never
/// overwrites — an occupied original location or a missing moved file is skipped.
/// </summary>
public sealed class UndoService(IFileSystem fileSystem)
{
	private readonly IFileSystem _fileSystem = fileSystem;

	public IReadOnlyList<UndoResult> Undo(
		IReadOnlyList<ManifestEntry> entries, bool dryRun, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		var results = new List<UndoResult>();
		var processed = 0;
		var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var preview = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

		foreach (var recorded in entries.Reverse())
		{
			cancellationToken.ThrowIfCancellationRequested();
			var entry = recorded;
			processed++;
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.MovingFiles, processed, entries.Count, entry.Source));

			try
			{
				// Compare canonical paths so equivalent separators and dot segments
				// cannot hide a dependency between a move and its duplicate rename.
				entry = entry with
				{
					Source = CanonicalPath(entry.Source),
					Destination = entry.Destination is null ? null : CanonicalPath(entry.Destination),
				};
				results.Add(entry.Action switch
				{
					Manifest.MoveAction or Manifest.DupeAction => UndoMove(entry, dryRun, blocked, preview),
					Manifest.RemoveDirectoryAction => UndoRemovedDirectory(entry, dryRun, preview),
					_ => new UndoResult(entry, Success: false, $"Unknown action '{entry.Action}'"),
				});
			}
			catch (Exception ex)
			{
				results.Add(new UndoResult(entry, Success: false, ex.Message));
			}

			// A failed C -> B means the file at B is unsafe to use for B -> A.
			if (!results[^1].Success && entry.Action is Manifest.MoveAction or Manifest.DupeAction)
			{
				blocked.Add(entry.Source);
			}
		}

		return results;
	}

	private static string CanonicalPath(string path)
	{
		if (!Path.IsPathFullyQualified(path))
		{
			throw new FormatException("Manifest paths must be absolute");
		}

		return Path.GetFullPath(path);
	}

	private UndoResult UndoMove(ManifestEntry entry, bool dryRun, HashSet<string> blocked, Dictionary<string, bool> preview)
	{
		if (entry.Destination is null)
		{
			return new UndoResult(entry, Success: false, "Manifest entry has no destination");
		}

		if (blocked.Contains(entry.Destination))
		{
			return new UndoResult(entry, Success: false, "A later move of this file could not be reversed");
		}

		_fileSystem.EnsureSafeDirectory(Path.GetDirectoryName(entry.Source)!);
		_fileSystem.EnsureSafeDirectory(Path.GetDirectoryName(entry.Destination)!);
		bool Exists(string path) => preview.TryGetValue(path, out var exists) ? exists : _fileSystem.FileExists(path);

		if (!Exists(entry.Destination))
		{
			return new UndoResult(entry, Success: false, "File is no longer at the recorded destination");
		}

		if (Exists(entry.Source) || _fileSystem.DirectoryExists(entry.Source))
		{
			return new UndoResult(entry, Success: false, "Original location is already occupied");
		}

		if (dryRun)
		{
			preview[entry.Destination] = false;
			preview[entry.Source] = true;
		}
		else
		{
			_fileSystem.CreateDirectory(Path.GetDirectoryName(entry.Source)!);
			_fileSystem.MoveFile(entry.Destination, entry.Source);
		}

		return new UndoResult(entry, Success: true);
	}

	private UndoResult UndoRemovedDirectory(ManifestEntry entry, bool dryRun, Dictionary<string, bool> preview)
	{
		// A duplicate rename can reuse a directory name after cleanup. In a
		// preview its reverse move already freed the path, but the file is still on disk.
		if (preview.TryGetValue(entry.Source, out var occupied))
		{
			return occupied
				? new UndoResult(entry, Success: false, "Directory location is occupied by a file")
				: new UndoResult(entry, Success: true);
		}

		_fileSystem.EnsureSafeDirectory(entry.Source);
		if (!dryRun)
		{
			_fileSystem.CreateDirectory(entry.Source);
		}

		return new UndoResult(entry, Success: true);
	}
}
