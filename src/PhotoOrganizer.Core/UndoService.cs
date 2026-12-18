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

		foreach (var entry in entries.Reverse())
		{
			cancellationToken.ThrowIfCancellationRequested();
			processed++;
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.MovingFiles, processed, entries.Count, entry.Source));

			try
			{
				results.Add(entry.Action switch
				{
					Manifest.MoveAction or Manifest.DupeAction => UndoMove(entry, dryRun, blocked, preview),
					Manifest.RemoveDirectoryAction => UndoRemovedDirectory(entry, dryRun),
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

	private UndoResult UndoMove(ManifestEntry entry, bool dryRun, HashSet<string> blocked, Dictionary<string, bool> preview)
	{
		if (entry.Destination is null)
		{
			return new UndoResult(entry, Success: false, "Manifest entry has no destination");
		}

		if (!Path.IsPathFullyQualified(entry.Source) || !Path.IsPathFullyQualified(entry.Destination))
		{
			return new UndoResult(entry, Success: false, "Manifest paths must be absolute");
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

	private UndoResult UndoRemovedDirectory(ManifestEntry entry, bool dryRun)
	{
		if (!Path.IsPathFullyQualified(entry.Source))
		{
			return new UndoResult(entry, Success: false, "Manifest paths must be absolute");
		}

		_fileSystem.EnsureSafeDirectory(entry.Source);
		if (!dryRun)
		{
			_fileSystem.CreateDirectory(entry.Source);
		}

		return new UndoResult(entry, Success: true);
	}
}
