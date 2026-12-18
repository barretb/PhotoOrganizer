using Spectre.Console;

namespace PhotoOrganizer.Cli;

/// <summary>
/// Routes output to the console and, when a log path was given, mirrors every line
/// (markup stripped) to that file so long runs leave a reviewable record.
/// </summary>
public sealed class RunLog : IDisposable
{
	private readonly StreamWriter? _writer;

	public RunLog(string? logPath)
	{
		if (logPath is not null)
		{
			var path = Path.GetFullPath(logPath);
			new Core.PhysicalFileSystem().EnsureSafeDirectory(Path.GetDirectoryName(path)!);
			_writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
		}
	}

	public void Emit(string markup)
	{
		AnsiConsole.MarkupLine(markup);
		_writer?.WriteLine(Markup.Remove(markup));
	}

	/// <summary>Writes to the log file only — for content already rendered to the console (e.g. tables).</summary>
	public void WritePlain(string line)
	{
		_writer?.WriteLine(line);
	}

	public void Dispose()
	{
		_writer?.Dispose();
	}
}
