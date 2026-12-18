using System.Diagnostics;
using PhotoOrganizer.Core;
using Spectre.Console;

namespace PhotoOrganizer.Cli;

/// <summary>
/// Renders Core progress updates as timestamped console log lines: a line when a
/// phase starts and finishes (with counts and duration), a throttled progress line
/// every few seconds showing position and the current file, and immediate warnings.
/// Thread-safe — updates arrive from parallel workers.
/// </summary>
public sealed class ProgressLogger(RunLog output)
{
	private readonly RunLog _output = output;

	private static readonly TimeSpan _progressLineInterval = TimeSpan.FromSeconds(2);

	private readonly Lock _gate = new();
	private readonly Stopwatch _phaseTimer = new();
	private readonly Stopwatch _sinceLastLine = new();
	private ProgressPhase? _phase;
	private int _processed;

	public int Failures { get; private set; }

	public void Report(ProgressUpdate update)
	{
		lock (_gate)
		{
			if (update.Phase != _phase)
			{
				FinishCurrentPhase();
				_phase = update.Phase;
				_processed = 0;
				_phaseTimer.Restart();
				_sinceLastLine.Restart();
				_output.Emit($"[grey]{Timestamp()}[/] {PhaseLabel(update.Phase)}…");
			}

			_processed = Math.Max(_processed, update.Processed);
			if (update.Failed)
			{
				Failures++;
			}

			if (update.Warning is not null)
			{
				_output.Emit($"[yellow]{Timestamp()} WARNING: {Markup.Escape(update.Warning)}[/]");
				return;
			}

			if (_sinceLastLine.Elapsed >= _progressLineInterval)
			{
				_sinceLastLine.Restart();
				var total = update.Total is { } t ? $" of {t:N0}" : string.Empty;
				var current = update.CurrentPath is { } p ? $" — {Markup.Escape(p)}" : string.Empty;
				_output.Emit($"[grey]{Timestamp()}   {update.Processed:N0}{total}{current}[/]");
			}
		}
	}

	/// <summary>Prints the completion line for the phase in progress, if any.</summary>
	public void Finish()
	{
		lock (_gate)
		{
			FinishCurrentPhase();
			_phase = null;
		}
	}

	private void FinishCurrentPhase()
	{
		if (_phase is { } phase)
		{
			_output.Emit(
				$"[grey]{Timestamp()}[/] {PhaseLabel(phase)} finished — {_processed:N0} item(s) in {_phaseTimer.Elapsed.TotalSeconds:N1}s");
		}
	}

	private static string Timestamp()
	{
		return $"[[{DateTime.Now:HH:mm:ss}]]";
	}

	private static string PhaseLabel(ProgressPhase phase)
	{
		return phase switch
		{
			ProgressPhase.Enumerating => "Scanning for files",
			ProgressPhase.ReadingMetadata => "Reading file metadata",
			ProgressPhase.PlanningDestinations => "Planning destinations",
			ProgressPhase.MovingFiles => "Moving files",
			ProgressPhase.CollectingFileSizes => "Collecting file sizes",
			ProgressPhase.ComparingCandidates => "Comparing duplicate candidates",
			ProgressPhase.ScanningDirectories => "Checking for empty directories",
			_ => phase.ToString(),
		};
	}
}
