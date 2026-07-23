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

		[CommandOption("--dry-run")]
		[Description("Preview every planned action without touching any file.")]
		public bool DryRun { get; init; }

		[CommandOption("--remove-empty")]
		[Description("After organizing, remove directories left empty by the moves.")]
		public bool RemoveEmpty { get; init; }

		[CommandOption("--threads <COUNT>")]
		[Description("Maximum number of parallel workers. Defaults to the processor count; use 1-2 for spinning hard drives.")]
		public int? Threads { get; init; }

		public override ValidationResult Validate()
		{
			if (Threads is < 1)
			{
				return ValidationResult.Error("--threads must be at least 1.");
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
			e.Cancel = true;
			cancellation.Cancel();
		};

		if (settings.DryRun)
		{
			AnsiConsole.MarkupLine("[yellow]Dry run — no files will be moved or renamed.[/]");
		}

		try
		{
			var organizeResults = RunOrganizePass(settings, source, fileSystem, reader, cancellation.Token);
			var removedDirectories = RunCleanupPass(settings, source, fileSystem, organizeResults, cancellation.Token);
			var dupeResults = RunDuplicatePass(settings, source, fileSystem, reader, organizeResults, cancellation.Token);

			RenderPlannedActions(settings, organizeResults, dupeResults, removedDirectories);
			RenderSummary(organizeResults, dupeResults, removedDirectories);
			RenderFailures(organizeResults.Concat(dupeResults));
		}
		catch (OperationCanceledException)
		{
			AnsiConsole.MarkupLine("[red]Cancelled.[/]");
			return 2;
		}

		return 0;
	}

	private static IReadOnlyList<FileAction> RunOrganizePass(
		Settings settings, string source, IFileSystem fileSystem, IMetadataReader reader, CancellationToken cancellationToken)
	{
		var service = new OrganizeService(fileSystem, reader);
		var options = new OrganizeOptions(source, settings.Recurse, settings.DryRun, settings.Threads);
		IReadOnlyList<FileAction> results = [];

		AnsiConsole.Status().Start("Organizing…", ctx =>
		{
			var gate = new object();
			var processed = 0;

			results = service.Organize(
				options,
				file =>
				{
					// The callback fires from parallel workers; Status is not thread-safe.
					lock (gate)
					{
						processed++;
						ctx.Status($"Organizing ({processed}): {Markup.Escape(Path.GetFileName(file))}");
					}
				},
				cancellationToken);
		});

		return results;
	}

	private static IReadOnlyList<string> RunCleanupPass(
		Settings settings, string source, IFileSystem fileSystem, IReadOnlyList<FileAction> organizeResults, CancellationToken cancellationToken)
	{
		if (!settings.RemoveEmpty)
		{
			return [];
		}

		var cleaner = new EmptyDirectoryCleaner(fileSystem);
		IReadOnlyList<string> removed = [];

		if (settings.DryRun)
		{
			var departing = organizeResults
				.Where(r => r.Type is FileActionType.Moved or FileActionType.MovedRenamed)
				.Select(r => r.SourcePath)
				.ToHashSet(StringComparer.OrdinalIgnoreCase);

			AnsiConsole.Status().Start("Predicting empty directories…", _ =>
			{
				removed = cleaner.PredictEmptyDirectories(source, departing, cancellationToken);
			});
		}
		else
		{
			AnsiConsole.Status().Start("Removing empty directories…", _ =>
			{
				removed = cleaner.RemoveEmptyDirectories(source, cancellationToken);
			});
		}

		return removed;
	}

	private static IReadOnlyList<FileAction> RunDuplicatePass(
		Settings settings, string source, IFileSystem fileSystem, IMetadataReader reader,
		IReadOnlyList<FileAction> organizeResults, CancellationToken cancellationToken)
	{
		if (!settings.FindDupes)
		{
			return [];
		}

		var finder = new DuplicateFinder(fileSystem, reader);
		IReadOnlyList<FileAction> results = [];

		AnsiConsole.Status().Start("Scanning for duplicates…", ctx =>
		{
			results = finder.FlagDuplicates(
				source,
				settings.DryRun,
				settings.DryRun ? organizeResults : [],
				settings.Threads,
				file => ctx.Status($"Scanning for duplicates: {Markup.Escape(Path.GetFileName(file))}"),
				cancellationToken);
		});

		return results;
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
		IReadOnlyList<FileAction> organizeResults, IReadOnlyList<FileAction> dupeResults, IReadOnlyList<string> removedDirectories)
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
		table.AddRow("Duplicates flagged", dupeResults.Count(r => r.Type == FileActionType.MovedRenamed).ToString());
		table.AddRow("Empty directories removed", removedDirectories.Count.ToString());
		table.AddRow("Failures", organizeResults.Concat(dupeResults).Count(r => r.Type == FileActionType.Failed).ToString());

		AnsiConsole.Write(table);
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
