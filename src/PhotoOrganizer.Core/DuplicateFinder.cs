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
	/// </summary>
	public IReadOnlyList<FileAction> FlagDuplicates(
		string organizedRoot,
		bool dryRun,
		IReadOnlyList<FileAction> plannedMoves,
		Action<string>? onFile,
		CancellationToken cancellationToken)
	{
		var candidates = CollectCandidates(organizedRoot, onFile, cancellationToken);
		candidates.AddRange(CollectPlannedCandidates(plannedMoves, cancellationToken));
		var plannedPaths = plannedMoves
			.Where(m => m.DestinationPath is not null)
			.Select(m => m.DestinationPath!)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var results = new List<FileAction>();
		var plannedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (var group in candidates.GroupBy(c => c.Signature))
		{
			var members = group.OrderBy(c => FileDate(c.ReadPath)).ToList();

			// The earliest file keeps its name; the rest are flagged.
			foreach (var candidate in members.Skip(1))
			{
				try
				{
					var desired = UniqueNameGenerator.AppendSuffix(candidate.Path, "-dupe");
					var destination = UniqueNameGenerator.MakeUnique(
						desired,
						p => plannedDestinations.Contains(p) || plannedPaths.Contains(p) || _fileSystem.FileExists(p));

					plannedDestinations.Add(destination);

					if (!dryRun)
					{
						_fileSystem.MoveFile(candidate.Path, destination);
					}

					results.Add(new FileAction(candidate.Path, destination, FileActionType.MovedRenamed, candidate.Category));
				}
				catch (Exception ex)
				{
					results.Add(new FileAction(candidate.Path, null, FileActionType.Failed, candidate.Category, ex.Message));
				}
			}
		}

		return results;
	}

	private List<Candidate> CollectCandidates(string organizedRoot, Action<string>? onFile, CancellationToken cancellationToken)
	{
		var roots = new (string Root, MediaCategory Category)[]
		{
			(Path.Combine(organizedRoot, OrganizeService.PhotosFolderName), MediaCategory.Photo),
			(Path.Combine(organizedRoot, OrganizeService.VideosFolderName), MediaCategory.Video),
		};

		var candidates = new List<Candidate>();

		foreach (var (root, category) in roots)
		{
			if (!_fileSystem.DirectoryExists(root))
			{
				continue;
			}

			foreach (var file in _fileSystem.EnumerateFiles(root, true))
			{
				cancellationToken.ThrowIfCancellationRequested();
				onFile?.Invoke(file);

				if (DupeSuffixPattern().IsMatch(Path.GetFileNameWithoutExtension(file)))
				{
					continue;
				}

				candidates.Add(new Candidate(file, file, category, BuildSignature(file, category)));
			}
		}

		return candidates;
	}

	private List<Candidate> CollectPlannedCandidates(IReadOnlyList<FileAction> plannedMoves, CancellationToken cancellationToken)
	{
		var candidates = new List<Candidate>();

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

			candidates.Add(new Candidate(
				move.DestinationPath,
				move.SourcePath,
				move.Category,
				BuildSignature(move.SourcePath, move.Category)));
		}

		return candidates;
	}

	private Signature BuildSignature(string file, MediaCategory category)
	{
		var size = _fileSystem.GetFileSize(file);
		MediaMetadata metadata;

		try
		{
			metadata = _metadataReader.Read(file, category);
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
	private sealed record Candidate(string Path, string ReadPath, MediaCategory Category, Signature Signature);
}
