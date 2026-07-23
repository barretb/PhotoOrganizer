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

		foreach (var entry in entries.Reverse())
		{
			cancellationToken.ThrowIfCancellationRequested();
			processed++;
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.MovingFiles, processed, entries.Count, entry.Source));

			try
			{
				results.Add(entry.Action switch
				{
					Manifest.MoveAction or Manifest.DupeAction => UndoMove(entry, dryRun),
					Manifest.RemoveDirectoryAction => UndoRemovedDirectory(entry, dryRun),
					_ => new UndoResult(entry, Success: false, $"Unknown action '{entry.Action}'"),
				});
			}
			catch (Exception ex)
			{
				results.Add(new UndoResult(entry, Success: false, ex.Message));
			}
		}

		return results;
	}

	private UndoResult UndoMove(ManifestEntry entry, bool dryRun)
	{
		if (entry.Destination is null)
		{
			return new UndoResult(entry, Success: false, "Manifest entry has no destination");
		}

		if (!Path.IsPathRooted(entry.Source) || !Path.IsPathRooted(entry.Destination))
		{
			return new UndoResult(entry, Success: false, "Manifest paths must be absolute");
		}

		if (!_fileSystem.FileExists(entry.Destination))
		{
			return new UndoResult(entry, Success: false, "File is no longer at the recorded destination");
		}

		if (_fileSystem.FileExists(entry.Source))
		{
			return new UndoResult(entry, Success: false, "Original location is already occupied");
		}

		if (!dryRun)
		{
			_fileSystem.CreateDirectory(Path.GetDirectoryName(entry.Source)!);
			_fileSystem.MoveFile(entry.Destination, entry.Source);
		}

		return new UndoResult(entry, Success: true);
	}

	private UndoResult UndoRemovedDirectory(ManifestEntry entry, bool dryRun)
	{
		if (!Path.IsPathRooted(entry.Source))
		{
			return new UndoResult(entry, Success: false, "Manifest paths must be absolute");
		}

		if (!dryRun)
		{
			_fileSystem.CreateDirectory(entry.Source);
		}

		return new UndoResult(entry, Success: true);
	}
}
