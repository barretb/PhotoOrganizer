using System.Diagnostics;

namespace PhotoOrganizer.Core;

public sealed class OrganizeService(IFileSystem fileSystem, IMetadataReader metadataReader)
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

		// Phase 0 (sequential): find candidate files, stopping at the batch size.
		// Seeing one file past the limit proves more work remains. Excluded files
		// are dropped here and never count toward the batch.
		var excludeFilter = new ExcludeFilter(options.ExcludePatterns ?? [], options.MinFileSizeBytes, _fileSystem);
		var files = new List<string>();
		var batchLimitReached = false;
		var excludedCount = 0;

		foreach (var file in EnumerateCandidateFiles(options, photosRoot, videosRoot, otherRoot))
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (excludeFilter.IsExcluded(file, options.SourcePath))
			{
				excludedCount++;
				continue;
			}

			if (options.BatchSize is { } limit && files.Count >= limit)
			{
				batchLimitReached = true;
				break;
			}

			files.Add(file);
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.Enumerating, files.Count, null, file));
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
				plans[item.index] = BuildPlan(item.path, photosRoot, videosRoot, otherRoot, options.ReprocessOrganized);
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
		var plannedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var moves = new List<(int Index, string SourcePath, string DestinationPath)>();
		var companionGroups = BuildCompanionGroups(plans);
		var planned = new bool[plans.Length];
		var planningProgress = 0;

		string? PlanFile(int index, string? desiredOverride)
		{
			var plan = plans[index];
			planned[index] = true;
			planningProgress++;
			onProgress?.Invoke(new ProgressUpdate(ProgressPhase.PlanningDestinations, planningProgress, plans.Length, plan.SourcePath));

			if (plan.EarlyResult is { } early)
			{
				results[index] = early;
				return null;
			}

			var desired = desiredOverride ?? plan.DesiredPath!;

			// A file already sitting at its computed destination stays put — checked
			// before uniqueness so it is never collision-renamed against itself.
			if (string.Equals(desired, plan.SourcePath, StringComparison.OrdinalIgnoreCase))
			{
				results[index] = new FileAction(plan.SourcePath, null, FileActionType.Skipped, plan.Category);
				return plan.SourcePath;
			}

			var destination = UniqueNameGenerator.MakeUnique(
				desired,
				p => plannedDestinations.Contains(p) || _fileSystem.FileExists(p));

			plannedDestinations.Add(destination);

			var type = string.Equals(destination, desired, StringComparison.OrdinalIgnoreCase)
				? FileActionType.Moved
				: FileActionType.MovedRenamed;

			results[index] = new FileAction(plan.SourcePath, destination, type, plan.Category);

			if (!options.DryRun)
			{
				moves.Add((index, plan.SourcePath, destination));
			}

			return destination;
		}

		for (var i = 0; i < plans.Length; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (planned[i])
			{
				continue;
			}

			if (!companionGroups.TryGetValue(i, out var members))
			{
				PlanFile(i, null);
				continue;
			}

			var primary = SelectPrimary(members, plans);

			if (plans[primary].EarlyResult is not null || plans[primary].DesiredPath is null)
			{
				foreach (var member in members.Where(m => !planned[m]))
				{
					PlanFile(member, null);
				}

				continue;
			}

			var primaryDestination = PlanFile(primary, null)!;
			var directory = Path.GetDirectoryName(primaryDestination)!;
			var baseName = Path.GetFileNameWithoutExtension(primaryDestination);

			foreach (var member in members.Where(m => m != primary))
			{
				var desired = Path.Combine(directory, baseName + Path.GetExtension(plans[member].SourcePath));
				PlanFile(member, desired);
			}
		}

		// Phase 3 (parallel): perform the moves — every destination is already unique,
		// so no two moves can target the same path.
		var movesProcessed = 0;

		Parallel.ForEach(moves, parallelOptions, move =>
		{
			try
			{
				_fileSystem.CreateDirectory(Path.GetDirectoryName(move.DestinationPath)!);
				_fileSystem.MoveFile(move.SourcePath, move.DestinationPath);
			}
			catch (Exception ex)
			{
				results[move.Index] = new FileAction(
					move.SourcePath, null, FileActionType.Failed, results[move.Index].Category, ex.Message);
			}

			onProgress?.Invoke(new ProgressUpdate(
				ProgressPhase.MovingFiles, Interlocked.Increment(ref movesProcessed), moves.Count, move.SourcePath));
		});

		return new OrganizeResult(results, batchLimitReached, excludedCount);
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

	/// <summary>
	/// Groups plan indices by (source directory, base name). A group qualifies when it
	/// has two or more members and at least one photo/video; members are media files
	/// and sidecar files — other files keep their independent handling.
	/// </summary>
	private static Dictionary<int, List<int>> BuildCompanionGroups(Plan[] plans)
	{
		var byKey = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

		for (var i = 0; i < plans.Length; i++)
		{
			var plan = plans[i];
			var isMedia = plan.Category is MediaCategory.Photo or MediaCategory.Video;

			if (!isMedia && !MediaClassifier.IsSidecar(plan.SourcePath))
			{
				continue;
			}

			var key = Path.GetDirectoryName(plan.SourcePath) + "|" + Path.GetFileNameWithoutExtension(plan.SourcePath);

			if (!byKey.TryGetValue(key, out var list))
			{
				byKey[key] = list = [];
			}

			list.Add(i);
		}

		var groups = new Dictionary<int, List<int>>();

		foreach (var members in byKey.Values)
		{
			if (members.Count < 2 || !members.Any(m => plans[m].Category is MediaCategory.Photo or MediaCategory.Video))
			{
				continue;
			}

			foreach (var member in members)
			{
				groups[member] = members;
			}
		}

		return groups;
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
