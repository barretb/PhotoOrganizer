using System.Text.RegularExpressions;

namespace PhotoOrganizer.Core;

public sealed partial class DuplicateFinder(IFileSystem fileSystem, IMetadataReader metadataReader)
{
	private readonly IFileSystem _fileSystem = fileSystem;
	private readonly IMetadataReader _metadataReader = metadataReader;

	public IReadOnlyList<FileAction> FlagDuplicates(string organizedRoot, bool dryRun, Action<string>? onFile, CancellationToken cancellationToken)
	{
		var candidates = CollectCandidates(organizedRoot, onFile, cancellationToken);
		var results = new List<FileAction>();
		var plannedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (var group in candidates.GroupBy(c => c.Signature))
		{
			var members = group.OrderBy(c => FileDate(c.Path)).ToList();

			// The earliest file keeps its name; the rest are flagged.
			foreach (var candidate in members.Skip(1))
			{
				try
				{
					var desired = UniqueNameGenerator.AppendSuffix(candidate.Path, "-dupe");
					var destination = UniqueNameGenerator.MakeUnique(
						desired,
						p => plannedDestinations.Contains(p) || _fileSystem.FileExists(p));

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

				candidates.Add(new Candidate(file, category, BuildSignature(file, category)));
			}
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

	private sealed record Candidate(string Path, MediaCategory Category, Signature Signature);
}
