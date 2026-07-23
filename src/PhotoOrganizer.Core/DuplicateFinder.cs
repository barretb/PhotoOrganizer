using System.Text.RegularExpressions;

namespace PhotoOrganizer.Core;

public sealed partial class DuplicateFinder(IFileSystem fileSystem, IMetadataReader metadataReader)
{
	private readonly IFileSystem _fileSystem = fileSystem;
	private readonly IMetadataReader _metadataReader = metadataReader;

	/// <summary>
	/// Flags likely duplicates under the organized tree. <paramref name="plannedMoves"/>
	/// lets a dry run include files that pass 1 only plans to move: each planned photo or
	/// video is treated as if it already lived at its planned destination, while its
	/// size, metadata, and dates are read from the still-in-place source file.
	/// Metadata is only read for files whose category and size collide with another
	/// file's — everything else is proven unique by size alone.
	/// </summary>
	public IReadOnlyList<FileAction> FlagDuplicates(
		string organizedRoot,
		bool dryRun,
		IReadOnlyList<FileAction> plannedMoves,
		int? maxDegreeOfParallelism,
		Action<ProgressUpdate>? onProgress,
		CancellationToken cancellationToken)
	{
		var entries = CollectEntries(organizedRoot, plannedMoves, onProgress, cancellationToken);
		var plannedPaths = plannedMoves
			.Where(m => m.DestinationPath is not null)
			.Select(m => m.DestinationPath!)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);

		var collidingEntries = entries
			.GroupBy(e => (e.Category, e.Size))
			.Where(g => g.Count() > 1)
			.SelectMany(g => g)
			.ToList();

		var signatures = new Signature[collidingEntries.Count];
		var signaturesProcessed = 0;

		Parallel.ForEach(
			collidingEntries.Select((entry, index) => (entry, index)),
			ParallelismDefaults.Build(maxDegreeOfParallelism, cancellationToken),
			item =>
			{
				var started = System.Diagnostics.Stopwatch.GetTimestamp();
				signatures[item.index] = BuildSignature(item.entry.ReadPath, item.entry.Category, item.entry.Size);
				var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
				var processed = Interlocked.Increment(ref signaturesProcessed);

				if (elapsed >= OrganizeService.DefaultSlowFileThreshold)
				{
					onProgress?.Invoke(new ProgressUpdate(
						ProgressPhase.ReadingMetadata, processed, collidingEntries.Count, item.entry.ReadPath,
						$"Slow file: {item.entry.ReadPath} took {elapsed.TotalSeconds:F1}s to read"));
				}

				onProgress?.Invoke(new ProgressUpdate(
					ProgressPhase.ReadingMetadata, processed, collidingEntries.Count, item.entry.ReadPath));
			});

		var results = new List<FileAction>();
		var plannedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		var groups = collidingEntries
			.Select((entry, index) => (Entry: entry, Signature: signatures[index]))
			.GroupBy(x => x.Signature);

		var compared = 0;

		foreach (var group in groups)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var members = group.OrderBy(x => FileDate(x.Entry.ReadPath)).ToList();
			compared += members.Count;
			onProgress?.Invoke(new ProgressUpdate(
				ProgressPhase.ComparingCandidates, compared, collidingEntries.Count, members[0].Entry.Path));

			// The earliest file keeps its name; the rest are flagged.
			foreach (var (entry, _) in members.Skip(1))
			{
				try
				{
					var desired = UniqueNameGenerator.AppendSuffix(entry.Path, "-dupe");
					var destination = UniqueNameGenerator.MakeUnique(
						desired,
						p => plannedDestinations.Contains(p) || plannedPaths.Contains(p) || _fileSystem.FileExists(p));

					plannedDestinations.Add(destination);

					if (!dryRun)
					{
						_fileSystem.MoveFile(entry.Path, destination);
					}

					results.Add(new FileAction(entry.Path, destination, FileActionType.MovedRenamed, entry.Category));
				}
				catch (Exception ex)
				{
					results.Add(new FileAction(entry.Path, null, FileActionType.Failed, entry.Category, ex.Message));
				}
			}
		}

		return results;
	}

	private List<Entry> CollectEntries(
		string organizedRoot, IReadOnlyList<FileAction> plannedMoves, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		var roots = new (string Root, MediaCategory Category)[]
		{
			(Path.Combine(organizedRoot, OrganizeService.PhotosFolderName), MediaCategory.Photo),
			(Path.Combine(organizedRoot, OrganizeService.VideosFolderName), MediaCategory.Video),
		};

		var entries = new List<Entry>();

		foreach (var (root, category) in roots)
		{
			if (!_fileSystem.DirectoryExists(root))
			{
				continue;
			}

			foreach (var file in _fileSystem.EnumerateFiles(root, true))
			{
				cancellationToken.ThrowIfCancellationRequested();

				if (DupeSuffixPattern().IsMatch(Path.GetFileNameWithoutExtension(file)))
				{
					continue;
				}

				entries.Add(new Entry(file, file, category, _fileSystem.GetFileSize(file)));
				onProgress?.Invoke(new ProgressUpdate(ProgressPhase.CollectingFileSizes, entries.Count, null, file));
			}
		}

		foreach (var move in plannedMoves)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (move.Category == MediaCategory.Unknown
				|| move.DestinationPath is null
				|| move.Type is not (FileActionType.Moved or FileActionType.MovedRenamed))
			{
				continue;
			}

			if (DupeSuffixPattern().IsMatch(Path.GetFileNameWithoutExtension(move.DestinationPath)))
			{
				continue;
			}

			entries.Add(new Entry(move.DestinationPath, move.SourcePath, move.Category, _fileSystem.GetFileSize(move.SourcePath)));
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.CollectingFileSizes, entries.Count, null, move.SourcePath));
		}

		return entries;
	}

	private Signature BuildSignature(string readPath, MediaCategory category, long size)
	{
		MediaMetadata metadata;

		try
		{
			metadata = _metadataReader.Read(readPath, category);
		}
		catch
		{
			metadata = MediaMetadata.Empty;
		}

		var hasSignature = category == MediaCategory.Photo
			? metadata is { Width: not null, Height: not null }
			: metadata is { Width: not null, Height: not null, Duration: not null };

		return hasSignature
			? new Signature(category, size, metadata.Width, metadata.Height, metadata.Duration, HasMetadata: true)
			: new Signature(category, size, null, null, null, HasMetadata: false);
	}

	private DateTime FileDate(string path)
	{
		var creation = _fileSystem.GetCreationTime(path);
		var lastWrite = _fileSystem.GetLastWriteTime(path);

		return creation <= lastWrite ? creation : lastWrite;
	}

	[GeneratedRegex(@"-dupe(-\d+)?$", RegexOptions.IgnoreCase)]
	private static partial Regex DupeSuffixPattern();

	private sealed record Signature(MediaCategory Category, long Size, int? Width, int? Height, TimeSpan? Duration, bool HasMetadata);

	/// <summary>Path is the file's (possibly planned) location in the organized tree; ReadPath is where its bytes live now.</summary>
	private sealed record Entry(string Path, string ReadPath, MediaCategory Category, long Size);
}
