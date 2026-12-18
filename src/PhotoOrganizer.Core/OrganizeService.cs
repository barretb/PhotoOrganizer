using System.Diagnostics;

namespace PhotoOrganizer.Core;

public sealed class OrganizeService(IFileSystem fileSystem, IMetadataReader metadataReader, RunManifest? manifest = null)
{
	public const string PhotosFolderName = "Photos";
	public const string VideosFolderName = "Videos";
	public const string OtherFolderName = "Other";
	public const string DuplicatesFolderName = "Duplicates";
	public const string StateFolderName = ".photoorganizer";

	public static readonly TimeSpan DefaultSlowFileThreshold = TimeSpan.FromSeconds(3);

	private readonly IFileSystem _fileSystem = fileSystem;
	private readonly DateResolver _dateResolver = new(metadataReader, fileSystem);

	public OrganizeResult Organize(OrganizeOptions options, Action<ProgressUpdate>? onProgress, CancellationToken cancellationToken)
	{
		var photosRoot = Path.Combine(options.SourcePath, PhotosFolderName);
		var videosRoot = Path.Combine(options.SourcePath, VideosFolderName);
		var otherRoot = Path.Combine(options.SourcePath, OtherFolderName);
		var slowThreshold = options.SlowFileThreshold ?? DefaultSlowFileThreshold;
		var parallelOptions = ParallelismDefaults.Build(options.MaxDegreeOfParallelism, cancellationToken);

		// Finish the current directory before cutting a batch. Companions need
		// not be adjacent in the enumeration. Reprocessing also needs dates to
		// distinguish work from files already in place.
		var excludeFilter = new ExcludeFilter(options.ExcludePatterns ?? [], options.MinFileSizeBytes, _fileSystem, options.ActiveLog);
		var files = new List<string>();
		var filterFailures = new Dictionary<string, Plan>(StringComparer.OrdinalIgnoreCase);
		var batchLimitReached = false;
		var excludedCount = 0;

		foreach (var file in EnumerateCandidateFiles(options, photosRoot, videosRoot, otherRoot))
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				if (excludeFilter.IsExcluded(file, options.SourcePath))
				{
					excludedCount++;
					continue;
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Keep the failure in the group so a size error cannot split a pair.
				var category = MediaClassifier.Classify(file);
				var failure = new FileAction(file, null, FileActionType.Failed, category, $"Could not check file size. {ex.Message}");
				filterFailures[file] = new Plan(file, category, null, failure, DateSource.FileSystem);
			}

			if (!options.ReprocessOrganized && options.BatchSize is { } limit && files.Count >= limit
				&& !PathsEqual(Path.GetDirectoryName(files[^1])!, Path.GetDirectoryName(file)!))
			{
				batchLimitReached = true;
				break;
			}

			files.Add(file);
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.Enumerating, files.Count, null, file));
		}

		if (!options.ReprocessOrganized && options.BatchSize is { } size && files.Count > size)
		{
			var selected = new HashSet<int>();
			foreach (var group in GroupFiles(files))
			{
				if (selected.Count > 0 && selected.Count + group.Count > size)
				{
					batchLimitReached = true;
					break;
				}

				selected.UnionWith(group);
			}

			files = files.Where((_, i) => selected.Contains(i)).ToList();
		}

		// Phase 1 (parallel): classify and resolve dates — the metadata reads dominate runtime.
		// Results land in an index-addressed array so ordering stays deterministic.
		var plans = new Plan[files.Count];
		var metadataProcessed = 0;

		Parallel.ForEach(
			files.Select((path, index) => (path, index)),
			parallelOptions,
			item =>
			{
				var started = Stopwatch.GetTimestamp();
				plans[item.index] = filterFailures.TryGetValue(item.path, out var failure)
					? failure
					: BuildPlan(item.path, photosRoot, videosRoot, otherRoot, options.ReprocessOrganized);
				var elapsed = Stopwatch.GetElapsedTime(started);
				var processed = Interlocked.Increment(ref metadataProcessed);

				if (elapsed >= slowThreshold)
				{
					onProgress?.Invoke(new ProgressUpdate(
						ProgressPhase.ReadingMetadata, processed, files.Count, item.path,
						$"Slow file: {item.path} took {elapsed.TotalSeconds:F1}s to read"));
				}

				onProgress?.Invoke(new ProgressUpdate(ProgressPhase.ReadingMetadata, processed, files.Count, item.path));
			});

		// Phase 2 (sequential): assign collision-free destinations in enumeration order.
		// Companion groups (RAW+JPEG, Live Photo pairs, sidecars) are planned together:
		// the primary's final folder and base name dictate its companions' destinations.
		var results = new FileAction[files.Count];
		var names = new DestinationNames(_fileSystem);
		var moves = new List<List<int>>();
		var moveCount = 0;
		var checkedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var planningProgress = 0;
		var accepted = new List<int>();

		foreach (var members in GroupFiles(files))
		{
			cancellationToken.ThrowIfCancellationRequested();
			var primary = members.Count == 1 ? members[0] : SelectPrimary(members, plans);
			var desired = plans[primary].DesiredPath;
			var failed = members.FirstOrDefault(i => plans[i].EarlyResult?.Type == FileActionType.Failed, -1);
			string? shared = null;

			string Target(string candidate, int i) => i == primary
				? candidate
				: Path.ChangeExtension(candidate, Path.GetExtension(files[i]));

			if (desired is not null && failed < 0)
			{
				CheckDirectory(desired);
				shared = UniqueNameGenerator.MakeUnique(desired, candidate =>
					members.Any(i => names.Occupied(Target(candidate, i), files[i])));
			}

			var pending = new List<int>();
			foreach (var i in members)
			{
				var plan = plans[i];
				onProgress?.Invoke(new ProgressUpdate(ProgressPhase.PlanningDestinations, ++planningProgress, plans.Length, plan.SourcePath));
				if (plan.EarlyResult is { } early)
				{
					results[i] = early;
					continue;
				}

				if (failed >= 0)
				{
					results[i] = Failed(i, $"Could not plan companion {files[failed]}");
					continue;
				}

				if (shared is null || PathsEqual(Target(shared, i), plan.SourcePath))
				{
					results[i] = new FileAction(plan.SourcePath, null, FileActionType.Skipped, plan.Category);
					continue;
				}

				var destination = Target(shared, i);
				names.Reserve(destination);
				var type = PathsEqual(shared, desired!) ? FileActionType.Moved : FileActionType.MovedRenamed;
				results[i] = new FileAction(plan.SourcePath, destination, type, plan.Category);
				pending.Add(i);
			}

			if (pending.Count > 0)
			{
				if (options.BatchSize is { } budget && moveCount > 0 && moveCount + pending.Count > budget)
				{
					batchLimitReached = true;
					break;
				}

				moves.Add(pending);
				moveCount += pending.Count;
			}

			accepted.AddRange(members);
		}

		FileAction Failed(int i, string error) => new(files[i], null, FileActionType.Failed, plans[i].Category, error);

		void CheckDirectory(string destination)
		{
			var directory = Path.GetDirectoryName(destination)!;
			if (checkedDirectories.Add(directory))
			{
				_fileSystem.EnsureSafeDirectory(directory);
			}
		}

		if (options.DryRun || moves.Count == 0)
		{
			return Outcome();
		}

		cancellationToken.ThrowIfCancellationRequested();
		manifest?.Prepare();

		// Parallelize across groups. Once started, finish or roll back the entire
		// group before honoring cancellation or calling external progress handlers.
		var movesProcessed = 0;
		Parallel.ForEach(moves, parallelOptions, group =>
		{
			MoveGroup(group, results);
			foreach (var i in group)
			{
				onProgress?.Invoke(new ProgressUpdate(
					ProgressPhase.MovingFiles, Interlocked.Increment(ref movesProcessed), moveCount, files[i]));
			}
		});

		return Outcome();

		OrganizeResult Outcome() => new(
			accepted.Count == results.Length ? results : accepted.Order().Select(i => results[i]).ToList(),
			batchLimitReached, excludedCount);
	}

	private void MoveGroup(List<int> group, FileAction[] results)
	{
		for (var position = 0; position < group.Count; position++)
		{
			var move = results[group[position]];
			try
			{
				_fileSystem.CreateDirectory(Path.GetDirectoryName(move.DestinationPath!)!);
				_fileSystem.MoveFile(move.SourcePath, move.DestinationPath!);
			}
			catch (Exception ex)
			{
				for (var j = group.Count - 1; j >= 0; j--)
				{
					var i = group[j];
					var member = results[i];
					if (j < position)
					{
						try
						{
							_fileSystem.MoveFile(member.DestinationPath!, member.SourcePath);
						}
						catch (Exception rollbackError)
						{
							// Keep the original move in the manifest for manual recovery.
							results[i] = member with
							{
								Type = FileActionType.Failed,
								Error = $"Could not return file from {member.DestinationPath}. {rollbackError.Message}",
							};
							continue;
						}

						manifest?.Record(new ManifestEntry(Manifest.RollbackAction, member.DestinationPath!, member.SourcePath));
					}

					results[i] = member with
					{
						Type = FileActionType.Failed,
						DestinationPath = null,
						Error = j == position ? ex.Message : $"Companion move failed for {move.SourcePath}",
					};
				}

				return;
			}

			manifest?.Record(new ManifestEntry(Manifest.MoveAction, move.SourcePath, move.DestinationPath));
		}
	}

	/// <summary>
	/// Enumerates candidate files without descending into the Photos/Videos/Other
	/// output trees, so re-runs over an already-organized library stay fast. With
	/// ReprocessOrganized the output trees are scanned too (always recursively,
	/// independent of the Recurse option).
	/// </summary>
	private IEnumerable<string> EnumerateCandidateFiles(OrganizeOptions options, string photosRoot, string videosRoot, string otherRoot)
	{
		foreach (var file in _fileSystem.EnumerateFiles(options.SourcePath, false))
		{
			yield return file;
		}

		if (options.Recurse)
		{
			var duplicatesRoot = Path.Combine(options.SourcePath, DuplicatesFolderName);
			var stateRoot = Path.Combine(options.SourcePath, StateFolderName);

			foreach (var directory in _fileSystem.EnumerateDirectories(options.SourcePath, false))
			{
				if (PathsEqual(directory, photosRoot) || PathsEqual(directory, videosRoot)
					|| PathsEqual(directory, otherRoot) || PathsEqual(directory, duplicatesRoot)
					|| PathsEqual(directory, stateRoot))
				{
					continue;
				}

				foreach (var file in _fileSystem.EnumerateFiles(directory, true))
				{
					yield return file;
				}
			}
		}

		if (!options.ReprocessOrganized)
		{
			yield break;
		}

		foreach (var outputRoot in new[] { photosRoot, videosRoot, otherRoot })
		{
			if (!_fileSystem.DirectoryExists(outputRoot))
			{
				continue;
			}

			foreach (var file in _fileSystem.EnumerateFiles(outputRoot, true))
			{
				yield return file;
			}
		}
	}

	private Plan BuildPlan(string file, string photosRoot, string videosRoot, string otherRoot, bool reprocessOrganized)
	{
		var category = MediaClassifier.Classify(file);

		// Quarantined duplicates are never touched, reprocessing or not.
		if (IsUnder(file, Path.Combine(Path.GetDirectoryName(photosRoot)!, DuplicatesFolderName)))
		{
			return new Plan(file, category, null, new FileAction(file, null, FileActionType.Skipped, category), DateSource.FileSystem);
		}

		// Safety net: unless reprocessing was requested, nothing already organized is
		// ever touched, even if enumeration yields it.
		if (!reprocessOrganized
			&& (IsUnder(file, photosRoot) || IsUnder(file, videosRoot) || IsUnder(file, otherRoot)))
		{
			return new Plan(file, category, null, new FileAction(file, null, FileActionType.Skipped, category), DateSource.FileSystem);
		}

		try
		{
			if (category == MediaCategory.Unknown)
			{
				return new Plan(file, category, Path.Combine(otherRoot, Path.GetFileName(file)), null, DateSource.FileSystem);
			}

			var resolution = _dateResolver.ResolveWithSource(file, category);
			var categoryRoot = category == MediaCategory.Photo ? photosRoot : videosRoot;
			var desired = Path.Combine(
				categoryRoot,
				resolution.Date.Year.ToString("D4"),
				resolution.Date.Month.ToString("D2"),
				Path.GetFileName(file));

			return new Plan(file, category, desired, null, resolution.Source);
		}
		catch (Exception ex)
		{
			return new Plan(file, category, null, new FileAction(file, null, FileActionType.Failed, category, ex.Message), DateSource.FileSystem);
		}
	}

	// Return whole groups in first-seen order. Sidecars alone are independent files.
	private static IEnumerable<List<int>> GroupFiles(List<string> files)
	{
		var groups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
		for (var i = 0; i < files.Count; i++)
		{
			if (MediaClassifier.CompanionKey(files[i]) is not { } key)
			{
				continue;
			}

			if (!groups.TryGetValue(key, out var members))
			{
				groups[key] = members = [];
			}

			members.Add(i);
		}

		for (var i = 0; i < files.Count; i++)
		{
			if (MediaClassifier.CompanionKey(files[i]) is { } key && groups[key] is { Count: > 1 } members
				&& members.Any(m => MediaClassifier.Classify(files[m]) != MediaCategory.Unknown))
			{
				if (members[0] == i)
				{
					yield return members;
				}
			}
			else
			{
				yield return [i];
			}
		}
	}

	/// <summary>The member with the most reliable date wins; photos beat videos on ties.</summary>
	private static int SelectPrimary(List<int> members, Plan[] plans)
	{
		return members
			.Where(m => plans[m].Category is MediaCategory.Photo or MediaCategory.Video)
			.OrderBy(m => plans[m].DateSource)
			.ThenBy(m => plans[m].Category == MediaCategory.Photo ? 0 : 1)
			.ThenBy(m => m)
			.First();
	}

	private static bool PathsEqual(string left, string right)
	{
		return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsUnder(string path, string root)
	{
		return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
			|| path.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}

	private sealed record Plan(string SourcePath, MediaCategory Category, string? DesiredPath, FileAction? EarlyResult, DateSource DateSource);
}
