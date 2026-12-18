using System.Text.RegularExpressions;

namespace PhotoOrganizer.Core;

public sealed partial class DuplicateFinder(IFileSystem fileSystem, IMetadataReader metadataReader,
	ExcludeFilter? filter = null, RunManifest? manifest = null)
{
	private readonly IFileSystem _fileSystem = fileSystem;
	private readonly IMetadataReader _metadataReader = metadataReader;

	/// <summary>
	/// Flags likely duplicates under the organized tree. <paramref name="plannedMoves"/>
	/// lets a dry run include files that pass 1 only plans to move: each planned photo or
	/// video is treated as if it already lived at its planned destination, while its
	/// size, metadata, and dates are read from the still-in-place source file.
	/// Metadata is only read for files whose category and size collide with another
	/// file's — everything else is proven unique by size alone. Signature matches are
	/// then confirmed byte-identical by comparing bytes after tiered hashing.
	/// When <paramref name="duplicatesRoot"/> is set, confirmed duplicates move there
	/// (mirroring their subpath) instead of being renamed with a -dupe suffix.
	/// </summary>
	public IReadOnlyList<FileAction> FlagDuplicates(
		string organizedRoot,
		bool dryRun,
		IReadOnlyList<FileAction> plannedMoves,
		int? maxDegreeOfParallelism,
		string? duplicatesRoot,
		Action<ProgressUpdate>? onProgress,
		CancellationToken cancellationToken)
	{
		var moves = plannedMoves.Where(m => m.DestinationPath is not null
			&& m.Type is FileActionType.Moved or FileActionType.MovedRenamed).ToList();
		var departing = moves.Select(m => m.SourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var plannedPaths = moves.Select(m => m.DestinationPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var entries = CollectEntries(organizedRoot, moves, departing, onProgress, cancellationToken);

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

		void ReportFailure(Entry entry, Exception error)
		{
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.ComparingCandidates, compared,
				collidingEntries.Count, entry.ReadPath, $"Could not compare {entry.ReadPath}: {error.Message}", Failed: true));
		}

		foreach (var group in groups)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var signatureMatches = group.Select(x => x.Entry).ToList();
			compared += signatureMatches.Count;
			onProgress?.Invoke(new ProgressUpdate(
				ProgressPhase.ComparingCandidates, compared, collidingEntries.Count, signatureMatches[0].Path));

			foreach (var matches in ConfirmByHash(signatureMatches, ReportFailure, cancellationToken))
			{
				var dated = new List<(Entry Entry, DateTime Date)>();
				foreach (var match in matches)
				{
					try
					{
						dated.Add((match, FileDate(match.ReadPath)));
					}
					catch (Exception ex)
					{
						ReportFailure(match, ex);
					}
				}

				var members = dated.OrderBy(x => x.Date).ThenBy(x => x.Entry.Path, StringComparer.OrdinalIgnoreCase).ToList();
				foreach (var (entry, _) in members.Skip(1))
				{
					cancellationToken.ThrowIfCancellationRequested();
					string destination;
					try
					{
						// A hash match is a candidate. Verify the bytes against the keeper.
						if (!_fileSystem.ContentsEqual(members[0].Entry.ReadPath, entry.ReadPath, cancellationToken))
						{
							continue;
						}

						var desired = duplicatesRoot is null
							? UniqueNameGenerator.AppendSuffix(entry.Path, "-dupe")
							: BuildDuplicatesFolderPath(entry.Path, organizedRoot, duplicatesRoot);

						_fileSystem.EnsureSafeDirectory(Path.GetDirectoryName(desired)!);
						destination = UniqueNameGenerator.MakeUnique(desired,
							p => plannedDestinations.Contains(p) || plannedPaths.Contains(p)
								|| (!departing.Contains(p) && (_fileSystem.FileExists(p) || _fileSystem.DirectoryExists(p))));
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						ReportFailure(entry, ex);
						continue;
					}

					if (!dryRun)
					{
						manifest?.Prepare();
						try
						{
							if (duplicatesRoot is not null)
							{
								_fileSystem.CreateDirectory(Path.GetDirectoryName(destination)!);
							}

							_fileSystem.MoveFile(entry.Path, destination);
						}
						catch (Exception ex)
						{
							results.Add(new FileAction(entry.Path, null, FileActionType.Failed, entry.Category, ex.Message));
							continue;
						}

						manifest?.Record(new ManifestEntry(Manifest.DupeAction, entry.Path, destination));
					}

					plannedDestinations.Add(destination);
					results.Add(new FileAction(entry.Path, destination, FileActionType.MovedRenamed, entry.Category));
				}
			}
		}

		return results;
	}

	/// <summary>
	/// Splits signature-matched entries into candidate groups: first by a
	/// hash of the leading 64 KB, then by a full-content hash. Files that cannot be
	/// hashed are never grouped.
	/// </summary>
	private List<List<Entry>> ConfirmByHash(List<Entry> signatureMatches, Action<Entry, Exception> reportFailure, CancellationToken token)
	{
		const long partialHashBytes = 64 * 1024;
		var confirmed = new List<List<Entry>>();

		foreach (var partialGroup in GroupByHash(signatureMatches, partialHashBytes, reportFailure, token).Where(g => g.Count > 1))
		{
			confirmed.AddRange(GroupByHash(partialGroup, null, reportFailure, token).Where(g => g.Count > 1));
		}

		return confirmed;
	}

	private List<List<Entry>> GroupByHash(List<Entry> entries, long? maxBytes, Action<Entry, Exception> reportFailure, CancellationToken token)
	{
		var byHash = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
		if (entries.Count < 2)
		{
			return [];
		}

		foreach (var entry in entries)
		{
			token.ThrowIfCancellationRequested();
			string key;

			try
			{
				key = _fileSystem.ComputeFileHash(entry.ReadPath, maxBytes);
			}
			catch (Exception ex)
			{
				reportFailure(entry, ex);
				continue;
			}

			if (!byHash.TryGetValue(key, out var list))
			{
				byHash[key] = list = [];
			}

			list.Add(entry);
		}

		return byHash.Values.ToList();
	}

	private static string BuildDuplicatesFolderPath(string path, string organizedRoot, string duplicatesRoot)
	{
		var relative = path.StartsWith(organizedRoot, StringComparison.OrdinalIgnoreCase)
			? path[organizedRoot.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			: Path.GetFileName(path);

		return Path.Combine(duplicatesRoot, relative);
	}

	private List<Entry> CollectEntries(
		string organizedRoot, List<FileAction> moves, HashSet<string> departing,
		Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		// Map each final location to the file that can be read today. Include
		// excluded sidecars when identifying groups so their partners stay put.
		var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var roots = new[] { OrganizeService.PhotosFolderName, OrganizeService.VideosFolderName };
		foreach (var folder in roots)
		{
			var root = Path.Combine(organizedRoot, folder);
			if (!_fileSystem.DirectoryExists(root))
			{
				continue;
			}

			foreach (var file in _fileSystem.EnumerateFiles(root, true))
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!departing.Contains(file))
				{
					files[file] = file;
				}
			}
		}

		foreach (var move in moves)
		{
			if (roots.Any(folder => move.DestinationPath!.StartsWith(
				Path.Combine(organizedRoot, folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
			{
				files[move.DestinationPath!] = move.SourcePath;
			}
		}

		var entries = new List<Entry>();
		foreach (var group in files.GroupBy(f => MediaClassifier.CompanionKey(f.Key), StringComparer.OrdinalIgnoreCase))
		{
			cancellationToken.ThrowIfCancellationRequested();
			// Flagging a single member would break a RAW pair, Live Photo or sidecar association.
			if (group.Key is null || group.Count() != 1)
			{
				continue;
			}

			var (path, readPath) = group.Single();
			var category = MediaClassifier.Classify(path);
			if (category == MediaCategory.Unknown || DupeSuffixPattern().IsMatch(Path.GetFileNameWithoutExtension(path))
				|| filter?.MatchesPath(path, organizedRoot) == true
				|| !TryGetSize(readPath, entries.Count, onProgress, out var size)
				|| filter?.IsExcluded(path, organizedRoot, size) == true)
			{
				continue;
			}

			entries.Add(new Entry(path, readPath, category, size));
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.CollectingFileSizes, entries.Count, null, readPath));
		}

		return entries;
	}

	private bool TryGetSize(string path, int processed, Action<ProgressUpdate>? onProgress, out long size)
	{
		try
		{
			size = _fileSystem.GetFileSize(path);
			return true;
		}
		catch (Exception ex)
		{
			size = 0;
			onProgress?.Invoke(new ProgressUpdate(
				ProgressPhase.CollectingFileSizes, processed, null, path,
				$"Could not read size of {path}: {ex.Message}", Failed: true));
			return false;
		}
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
