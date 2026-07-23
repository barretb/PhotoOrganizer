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

		if (settings.DryRun)
		{
			AnsiConsole.MarkupLine("[yellow]Dry run — no files will be moved or renamed.[/]");
		}

		var logger = new ProgressLogger();

		try
		{
			var organizeOutcome = RunOrganizePass(settings, source, fileSystem, reader, logger, cancellation.Token);
			var organizeResults = organizeOutcome.Actions;
			var removedDirectories = RunCleanupPass(settings, source, fileSystem, organizeResults, logger, cancellation.Token);
			var dupeResults = RunDuplicatePass(settings, source, fileSystem, reader, organizeResults, logger, cancellation.Token);
			logger.Finish();

			RenderPlannedActions(settings, organizeResults, dupeResults, removedDirectories);
			RenderSummary(organizeResults, dupeResults, removedDirectories, organizeOutcome.ExcludedCount);
			RenderFailures(organizeResults.Concat(dupeResults));

			WriteManifest(settings, source, organizeResults, dupeResults, removedDirectories);

			if (organizeOutcome.BatchLimitReached)
			{
				AnsiConsole.MarkupLine(
					$"[yellow]Batch size of {settings.BatchSize:N0} reached — there may be more files to process. " +
					"Run the command again to continue.[/]");
			}
		}
		catch (OperationCanceledException)
		{
			logger.Finish();
			AnsiConsole.MarkupLine("[red]Cancelled.[/]");
			return 2;
		}

		return 0;
	}

	private static OrganizeResult RunOrganizePass(
		Settings settings, string source, IFileSystem fileSystem, IMetadataReader reader,
		ProgressLogger logger, CancellationToken cancellationToken)
	{
		var service = new OrganizeService(fileSystem, reader);
		var options = new OrganizeOptions(
			source, settings.Recurse, settings.DryRun, settings.Threads,
			ReprocessOrganized: settings.Reprocess, BatchSize: settings.BatchSize,
			ExcludePatterns: settings.Exclude, MinFileSizeBytes: settings.MinSize);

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
		IReadOnlyList<string> removedDirectories)
	{
		if (!settings.DryRun)
		{
			return;
		}

		foreach (var action in organizeResults.Concat(dupeResults))
		{
			if (action.Type is FileActionType.Moved or FileActionType.MovedRenamed)
			{
				AnsiConsole.MarkupLine(
					$"[grey]{Markup.Escape(action.SourcePath)}[/] -> [green]{Markup.Escape(action.DestinationPath!)}[/]");
			}
		}

		foreach (var directory in removedDirectories)
		{
			AnsiConsole.MarkupLine($"[grey]would remove empty directory:[/] [yellow]{Markup.Escape(directory)}[/]");
		}
	}

	private static void RenderSummary(
		IReadOnlyList<FileAction> organizeResults, IReadOnlyList<FileAction> dupeResults,
		IReadOnlyList<string> removedDirectories, int excludedCount)
	{
		var moved = organizeResults
			.Where(r => r.Type is FileActionType.Moved or FileActionType.MovedRenamed)
			.ToList();

		var table = new Table().Border(TableBorder.Rounded).Title("Summary");
		table.AddColumn("Result");
		table.AddColumn(new TableColumn("Count").RightAligned());

		table.AddRow("Photos organized", moved.Count(r => r.Category == MediaCategory.Photo).ToString());
		table.AddRow("Videos organized", moved.Count(r => r.Category == MediaCategory.Video).ToString());
		table.AddRow("Other files moved", moved.Count(r => r.Category == MediaCategory.Unknown).ToString());
		table.AddRow("Renamed (name collision)", organizeResults.Count(r => r.Type == FileActionType.MovedRenamed).ToString());
		table.AddRow("Skipped (already organized)", organizeResults.Count(r => r.Type == FileActionType.Skipped).ToString());
		table.AddRow("Excluded by filters", excludedCount.ToString());
		table.AddRow("Duplicates flagged", dupeResults.Count(r => r.Type == FileActionType.MovedRenamed).ToString());
		table.AddRow("Empty directories removed", removedDirectories.Count.ToString());
		table.AddRow("Failures", organizeResults.Concat(dupeResults).Count(r => r.Type == FileActionType.Failed).ToString());

		AnsiConsole.Write(table);
	}

	private static void WriteManifest(
		Settings settings, string source, IReadOnlyList<FileAction> organizeResults,
		IReadOnlyList<FileAction> dupeResults, IReadOnlyList<string> removedDirectories)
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
			AnsiConsole.MarkupLine(
				$"[grey]Manifest written to {Markup.Escape(manifestPath)} — reverse this run with:[/] photoorganizer undo \"{Markup.Escape(manifestPath)}\"");
		}
		catch (Exception ex)
		{
			AnsiConsole.MarkupLine($"[yellow]Could not write the manifest: {Markup.Escape(ex.Message)}[/]");
		}
	}

	private static void RenderFailures(IEnumerable<FileAction> results)
	{
		foreach (var failure in results.Where(r => r.Type == FileActionType.Failed))
		{
			AnsiConsole.MarkupLine(
				$"[red]Failed:[/] {Markup.Escape(failure.SourcePath)} — {Markup.Escape(failure.Error ?? "unknown error")}");
		}
	}
}
