using System.ComponentModel;
using PhotoOrganizer.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace PhotoOrganizer.Cli;

public sealed class UndoCommand : Command<UndoCommand.Settings>
{
	public sealed class Settings : CommandSettings
	{
		[CommandArgument(0, "<manifestPath>")]
		[Description("Path to a manifest CSV written by a previous run.")]
		public string ManifestPath { get; init; } = string.Empty;

		[CommandOption("--dry-run")]
		[Description("Preview what would be restored without touching any file.")]
		public bool DryRun { get; init; }

		public override ValidationResult Validate()
		{
			return File.Exists(ManifestPath)
				? ValidationResult.Success()
				: ValidationResult.Error($"Manifest file not found: {ManifestPath}");
		}
	}

	public override int Execute(CommandContext context, Settings settings)
	{
		var entries = Manifest.Parse(File.ReadAllText(settings.ManifestPath));

		if (entries.Count == 0)
		{
			AnsiConsole.MarkupLine("[yellow]The manifest contains no entries.[/]");
			return 0;
		}

		if (settings.DryRun)
		{
			AnsiConsole.MarkupLine("[yellow]Dry run — nothing will be restored.[/]");
		}

		using var cancellation = new CancellationTokenSource();
		Console.CancelKeyPress += (_, e) =>
		{
			if (!cancellation.IsCancellationRequested)
			{
				e.Cancel = true;
				cancellation.Cancel();
			}
		};

		using var log = new RunLog(null);
		var logger = new ProgressLogger(log);
		IReadOnlyList<UndoResult> results;

		try
		{
			results = new UndoService(new PhysicalFileSystem())
				.Undo(entries, settings.DryRun, logger.Report, cancellation.Token);
			logger.Finish();
		}
		catch (OperationCanceledException)
		{
			logger.Finish();
			AnsiConsole.MarkupLine("[red]Cancelled.[/]");
			return 2;
		}

		var restored = results.Count(r => r.Success);
		AnsiConsole.MarkupLine($"Restored [green]{restored:N0}[/] of {results.Count:N0} recorded action(s).");

		foreach (var failure in results.Where(r => !r.Success))
		{
			AnsiConsole.MarkupLine(
				$"[yellow]Skipped:[/] {Markup.Escape(failure.Entry.Destination ?? failure.Entry.Source)} — {Markup.Escape(failure.Reason ?? "unknown reason")}");
		}

		return 0;
	}
}
