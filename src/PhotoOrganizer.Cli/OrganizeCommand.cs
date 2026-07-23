using System.ComponentModel;
using PhotoOrganizer.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace PhotoOrganizer.Cli;

public sealed class OrganizeCommand : Command<OrganizeCommand.Settings>
{
	public sealed class Settings : CommandSettings
	{
		[CommandArgument(0, "<sourcePath>")]
		[Description("Folder whose files will be organized into Photos, Videos and Other subfolders.")]
		public string SourcePath { get; init; } = string.Empty;

		[CommandOption("-r|--recurse")]
		[Description("Also scan subdirectories of the source folder.")]
		public bool Recurse { get; init; }

		[CommandOption("--find-dupes")]
		[Description("Second pass: flag likely duplicates in the organized folders with a -dupe suffix.")]
		public bool FindDupes { get; init; }

		[CommandOption("--dupe-folder")]
		[Description("With --find-dupes: move confirmed duplicates into a Duplicates folder (mirroring their subpath) instead of renaming them in place.")]
		public bool DupeFolder { get; init; }

		[CommandOption("--dry-run")]
		[Description("Preview every planned action without touching any file.")]
		public bool DryRun { get; init; }

		[CommandOption("--remove-empty")]
		[Description("After organizing, remove directories left empty by the moves.")]
		public bool RemoveEmpty { get; init; }

		[CommandOption("--reprocess")]
		[Description("Also re-evaluate files already inside Photos, Videos and Other, moving any whose correct folder has changed. These folders are ignored by default.")]
		public bool Reprocess { get; init; }

		[CommandOption("--threads <COUNT>")]
		[Description("Maximum number of parallel workers. Defaults to the processor count; use 1-2 for spinning hard drives.")]
		public int? Threads { get; init; }

		[CommandOption("--exclude <PATTERN>")]
		[Description("Glob pattern to skip; matched against file names and folder names (e.g. \"*.tmp\", \"@eaDir\"). Repeatable.")]
		public string[]? Exclude { get; init; }

		[CommandOption("--min-size <BYTES>")]
		[Description("Skip files smaller than this many bytes (e.g. 10240 to ignore thumbnails).")]
		public long? MinSize { get; init; }

		[CommandOption("--log <PATH>")]
		[Description("Also write all progress output, the summary, and failures to this file.")]
		public string? LogPath { get; init; }

		[CommandOption("--batch-size <COUNT>")]
		[Description("Process at most this many files, then stop. A notice is printed if more files remain.")]
		public int? BatchSize { get; init; }

		public override ValidationResult Validate()
		{
			if (Threads is < 1)
			{
				return ValidationResult.Error("--threads must be at least 1.");
			}

			if (BatchSize is < 1)
			{
				return ValidationResult.Error("--batch-size must be at least 1.");
			}

			if (MinSize is < 0)
			{
				return ValidationResult.Error("--min-size cannot be negative.");
			}

			return System.IO.Directory.Exists(SourcePath)
				? ValidationResult.Success()
				: ValidationResult.Error($"Source folder not found: {SourcePath}");
		}
	}

	public override int Execute(CommandContext context, Settings settings)
	{
		var source = Path.GetFullPath(settings.SourcePath);
		var fileSystem = new PhysicalFileSystem();
		var reader = new MetadataReader();

		using var cancellation = new CancellationTokenSource();
		Console.CancelKeyPress += (_, e) =>
		{
			// First Ctrl+C: cancel cooperatively. Second Ctrl+C: let the process die,
			// so a run blocked inside the filesystem can still be killed.
			if (!cancellation.IsCancellationRequested)
			{
				e.Cancel = true;
				cancellation.Cancel();
				AnsiConsole.MarkupLine("[yellow]Cancelling — press Ctrl+C again to force quit.[/]");
			}
		};

		RunLog log;

		try
		{
			log = new RunLog(settings.LogPath);
		}
		catch (Exception ex)
		{
			AnsiConsole.MarkupLine($"[red]Could not open log file: {Markup.Escape(ex.Message)}[/]");
			return 1;
		}

		using (log)
		{
			if (settings.DryRun)
			{
				log.Emit("[yellow]Dry run — no files will be moved or renamed.[/]");
			}

			var logger = new ProgressLogger(log);

			try
			{
				var organizeOutcome = RunOrganizePass(settings, source, fileSystem, reader, logger, cancellation.Token);
				var organizeResults = organizeOutcome.Actions;
				var removedDirectories = RunCleanupPass(settings, source, fileSystem, organizeResults, logger, cancellation.Token);
				var dupeResults = RunDuplicatePass(settings, source, fileSystem, reader, organizeResults, logger, cancellation.Token);
				logger.Finish();

				RenderPlannedActions(settings, organizeResults, dupeResults, removedDirectories, log);
				RenderSummary(organizeResults, dupeResults, removedDirectories, organizeOutcome.ExcludedCount, log);
				RenderFailures(organizeResults.Concat(dupeResults), log);

				WriteManifest(settings, source, organizeResults, dupeResults, removedDirectories, log);

				if (organizeOutcome.BatchLimitReached)
				{
					log.Emit(
						$"[yellow]Batch size of {settings.BatchSize:N0} reached — there may be more files to process. " +
						"Run the command again to continue.[/]");
				}
			}
			catch (OperationCanceledException)
			{
				logger.Finish();
				log.Emit("[red]Cancelled.[/]");
				return 2;
			}
		}

		return 0;
	}

	private static OrganizeResult RunOrganizePass(
		Settings settings, string source, IFileSystem fileSystem, IMetadataReader reader,
		ProgressLogger logger, CancellationToken cancellationToken)
	{
		var service = new OrganizeService(fileSystem, reader);

		// The active log file must never be organized out from under its own writer.
		var excludes = settings.Exclude ?? [];

		if (settings.LogPath is { } logPath)
		{
			excludes = [.. excludes, Path.GetFileName(logPath)];
		}

		var options = new OrganizeOptions(
			source, settings.Recurse, settings.DryRun, settings.Threads,
			ReprocessOrganized: settings.Reprocess, BatchSize: settings.BatchSize,
			ExcludePatterns: excludes, MinFileSizeBytes: settings.MinSize);

		return service.Organize(options, logger.Report, cancellationToken);
	}

	private static IReadOnlyList<string> RunCleanupPass(
		Settings settings, string source, IFileSystem fileSystem, IReadOnlyList<FileAction> organizeResults,
		ProgressLogger logger, CancellationToken cancellationToken)
	{
		if (!settings.RemoveEmpty)
		{
			return [];
		}

		var cleaner = new EmptyDirectoryCleaner(fileSystem);

		if (settings.DryRun)
		{
			var departing = organizeResults
				.Where(r => r.Type is FileActionType.Moved or FileActionType.MovedRenamed)
				.Select(r => r.SourcePath)
				.ToHashSet(StringComparer.OrdinalIgnoreCase);

			return cleaner.PredictEmptyDirectories(source, departing, logger.Report, cancellationToken);
		}

		return cleaner.RemoveEmptyDirectories(source, logger.Report, cancellationToken);
	}

	private static IReadOnlyList<FileAction> RunDuplicatePass(
		Settings settings, string source, IFileSystem fileSystem, IMetadataReader reader,
		IReadOnlyList<FileAction> organizeResults, ProgressLogger logger, CancellationToken cancellationToken)
	{
		if (!settings.FindDupes)
		{
			return [];
		}

		var finder = new DuplicateFinder(fileSystem, reader);

		return finder.FlagDuplicates(
			source,
			settings.DryRun,
			settings.DryRun ? organizeResults : [],
			settings.Threads,
			settings.DupeFolder ? Path.Combine(source, OrganizeService.DuplicatesFolderName) : null,
			logger.Report,
			cancellationToken);
	}

	private static void RenderPlannedActions(
		Settings settings, IReadOnlyList<FileAction> organizeResults, IReadOnlyList<FileAction> dupeResults,
		IReadOnlyList<string> removedDirectories, RunLog log)
	{
		if (!settings.DryRun)
		{
			return;
		}

		foreach (var action in organizeResults.Concat(dupeResults))
		{
			if (action.Type is FileActionType.Moved or FileActionType.MovedRenamed)
			{
				log.Emit(
					$"[grey]{Markup.Escape(action.SourcePath)}[/] -> [green]{Markup.Escape(action.DestinationPath!)}[/]");
			}
		}

		foreach (var directory in removedDirectories)
		{
			log.Emit($"[grey]would remove empty directory:[/] [yellow]{Markup.Escape(directory)}[/]");
		}
	}

	private static void RenderSummary(
		IReadOnlyList<FileAction> organizeResults, IReadOnlyList<FileAction> dupeResults,
		IReadOnlyList<string> removedDirectories, int excludedCount, RunLog log)
	{
		var moved = organizeResults
			.Where(r => r.Type is FileActionType.Moved or FileActionType.MovedRenamed)
			.ToList();

		var rows = new (string Label, int Count)[]
		{
			("Photos organized", moved.Count(r => r.Category == MediaCategory.Photo)),
			("Videos organized", moved.Count(r => r.Category == MediaCategory.Video)),
			("Other files moved", moved.Count(r => r.Category == MediaCategory.Unknown)),
			("Renamed (name collision)", organizeResults.Count(r => r.Type == FileActionType.MovedRenamed)),
			("Skipped (already organized)", organizeResults.Count(r => r.Type == FileActionType.Skipped)),
			("Excluded by filters", excludedCount),
			("Duplicates flagged", dupeResults.Count(r => r.Type == FileActionType.MovedRenamed)),
			("Empty directories removed", removedDirectories.Count),
			("Failures", organizeResults.Concat(dupeResults).Count(r => r.Type == FileActionType.Failed)),
		};

		var table = new Table().Border(TableBorder.Rounded).Title("Summary");
		table.AddColumn("Result");
		table.AddColumn(new TableColumn("Count").RightAligned());
		log.WritePlain("Summary:");

		foreach (var (label, count) in rows)
		{
			table.AddRow(label, count.ToString());
			log.WritePlain($"  {label}: {count}");
		}

		AnsiConsole.Write(table);
	}

	private static void WriteManifest(
		Settings settings, string source, IReadOnlyList<FileAction> organizeResults,
		IReadOnlyList<FileAction> dupeResults, IReadOnlyList<string> removedDirectories, RunLog log)
	{
		if (settings.DryRun)
		{
			return;
		}

		// Chronological order (moves, directory removals, dupe renames) so that
		// reversed replay during undo restores state correctly.
		var entries = organizeResults
			.Where(r => r.Type is FileActionType.Moved or FileActionType.MovedRenamed)
			.Select(r => new ManifestEntry(Manifest.MoveAction, r.SourcePath, r.DestinationPath))
			.Concat(removedDirectories.Select(d => new ManifestEntry(Manifest.RemoveDirectoryAction, d, null)))
			.Concat(dupeResults
				.Where(r => r.Type == FileActionType.MovedRenamed)
				.Select(r => new ManifestEntry(Manifest.DupeAction, r.SourcePath, r.DestinationPath)))
			.ToList();

		if (entries.Count == 0)
		{
			return;
		}

		try
		{
			var stateFolder = Path.Combine(source, OrganizeService.StateFolderName);
			Directory.CreateDirectory(stateFolder);
			var manifestPath = Path.Combine(stateFolder, $"manifest-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
			File.WriteAllText(manifestPath, Manifest.Serialize(entries));
			log.Emit(
				$"[grey]Manifest written to {Markup.Escape(manifestPath)} — reverse this run with:[/] photoorganizer undo \"{Markup.Escape(manifestPath)}\"");
		}
		catch (Exception ex)
		{
			log.Emit($"[yellow]Could not write the manifest: {Markup.Escape(ex.Message)}[/]");
		}
	}

	private static void RenderFailures(IEnumerable<FileAction> results, RunLog log)
	{
		foreach (var failure in results.Where(r => r.Type == FileActionType.Failed))
		{
			log.Emit(
				$"[red]Failed:[/] {Markup.Escape(failure.SourcePath)} — {Markup.Escape(failure.Error ?? "unknown error")}");
		}
	}
}
