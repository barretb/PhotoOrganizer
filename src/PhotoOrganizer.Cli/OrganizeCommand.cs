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
		[Description("Flag byte-identical standalone media in Photos and Videos. Skip companion groups.")]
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
		[Description("Create a new log with progress, summary and failures. Ignored during --dry-run.")]
		public string? LogPath { get; init; }

		[CommandOption("--batch-size <COUNT>")]
		[Description("Target this many files per batch. A larger first companion group stays together.")]
		public int? BatchSize { get; init; }

		public override ValidationResult Validate()
		{
			if (DupeFolder && !FindDupes)
			{
				return ValidationResult.Error("--dupe-folder requires --find-dupes.");
			}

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
		var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.SourcePath));
		var fileSystem = new PhysicalFileSystem();
		var reader = new MetadataReader();

		using var cancellation = new CancellationTokenSource();
		void Cancel(object? sender, ConsoleCancelEventArgs e)
		{
			if (!cancellation.IsCancellationRequested)
			{
				e.Cancel = true;
				cancellation.Cancel();
				AnsiConsole.MarkupLine("[yellow]Cancelling — press Ctrl+C again to force quit.[/]");
			}
		}

		Console.CancelKeyPress += Cancel;
		try
		{
			fileSystem.EnsureSafeDirectory(Path.Combine(source, OrganizeService.StateFolderName));
			var activeLog = !settings.DryRun && settings.LogPath is { } path ? Path.GetFullPath(path) : null;
			using var log = new RunLog(activeLog);
			if (settings.DryRun)
			{
				log.Emit("[yellow]Dry run — no files will be changed.[/]");
				if (settings.LogPath is not null)
				{
					log.Emit("[yellow]Ignoring --log during --dry-run.[/]");
				}
			}

			var logger = new ProgressLogger(log);
			using var manifest = settings.DryRun ? null : new RunManifest(source);
			var filter = new ExcludeFilter(settings.Exclude ?? [], settings.MinSize, fileSystem, activeLog);
			var options = new OrganizeOptions(
				source, settings.Recurse, settings.DryRun, settings.Threads,
				ReprocessOrganized: settings.Reprocess, BatchSize: settings.BatchSize,
				ExcludePatterns: settings.Exclude, MinFileSizeBytes: settings.MinSize, ActiveLog: activeLog);

			try
			{
				var outcome = new OrganizeService(fileSystem, reader, manifest).Organize(options, logger.Report, cancellation.Token);
				var organizeResults = outcome.Actions;
				var cleaner = new EmptyDirectoryCleaner(fileSystem, filter, manifest);
				var removedDirectories = RunCleanupPass(settings, source, cleaner, organizeResults, logger, cancellation.Token);
				var finder = new DuplicateFinder(fileSystem, reader, filter, manifest);
				var dupeResults = RunDuplicatePass(settings, source, finder, organizeResults, removedDirectories, logger, cancellation.Token);
				logger.Finish();

				RenderPlannedActions(settings, organizeResults, dupeResults, removedDirectories, log);
				var failures = logger.Failures + organizeResults.Concat(dupeResults).Count(r => r.Type == FileActionType.Failed);
				RenderSummary(organizeResults, dupeResults, removedDirectories, outcome.ExcludedCount, failures, log);
				RenderFailures(organizeResults.Concat(dupeResults), log);

				if (outcome.BatchLimitReached)
				{
					log.Emit("[yellow]More files remain. Run the command again to continue the next batch.[/]");
				}

				return failures == 0 ? 0 : 1;
			}
			catch (OperationCanceledException)
			{
				logger.Finish();
				log.Emit("[red]Cancelled.[/]");
				return 2;
			}
			finally
			{
				if (manifest?.FilePath is { } manifestPath)
				{
					log.Emit($"[grey]Undo this run with[/] photoorganizer undo \"{Markup.Escape(manifestPath)}\"");
				}
			}
		}
		catch (Exception ex)
		{
			AnsiConsole.MarkupLine($"[red]Run failed. {Markup.Escape(ex.Message)}[/]");
			return 1;
		}
		finally
		{
			Console.CancelKeyPress -= Cancel;
		}
	}

	private static IReadOnlyList<string> RunCleanupPass(
		Settings settings, string source, EmptyDirectoryCleaner cleaner, IReadOnlyList<FileAction> organizeResults,
		ProgressLogger logger, CancellationToken cancellationToken)
	{
		if (!settings.RemoveEmpty)
		{
			return [];
		}

		if (settings.DryRun)
		{
			var departing = organizeResults
				.Where(r => r.Type is FileActionType.Moved or FileActionType.MovedRenamed)
				.Select(r => r.SourcePath)
				.ToHashSet(StringComparer.OrdinalIgnoreCase);

			var arriving = organizeResults.Where(r => r.DestinationPath is not null).Select(r => r.DestinationPath!);
			return cleaner.PredictEmptyDirectories(source, departing, logger.Report, cancellationToken, arriving);
		}

		return cleaner.RemoveEmptyDirectories(source, logger.Report, cancellationToken);
	}

	private static IReadOnlyList<FileAction> RunDuplicatePass(
		Settings settings, string source, DuplicateFinder finder,
		IReadOnlyList<FileAction> organizeResults, IReadOnlyList<string> removedDirectories,
		ProgressLogger logger, CancellationToken cancellationToken)
	{
		if (!settings.FindDupes)
		{
			return [];
		}

		return finder.FlagDuplicates(
			source,
			settings.DryRun,
			settings.DryRun ? organizeResults : [],
			settings.Threads,
			settings.DupeFolder ? Path.Combine(source, OrganizeService.DuplicatesFolderName) : null,
			logger.Report,
			cancellationToken,
			removedDirectories);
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
		IReadOnlyList<string> removedDirectories, int excludedCount, int failures, RunLog log)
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
			("Failures", failures),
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

	private static void RenderFailures(IEnumerable<FileAction> results, RunLog log)
	{
		foreach (var failure in results.Where(r => r.Type == FileActionType.Failed))
		{
			log.Emit(
				$"[red]Failed:[/] {Markup.Escape(failure.SourcePath)} — {Markup.Escape(failure.Error ?? "unknown error")}");
		}
	}
}
