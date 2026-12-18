namespace PhotoOrganizer.Core;

/// <summary>One append-only undo log shared by all passes of a real run.</summary>
public sealed class RunManifest(string source) : IDisposable
{
	private readonly Lock _gate = new();
	private StreamWriter? _writer;

	public string? FilePath { get; private set; }

	// Called before the first mutation of each pass, outside per-file error handling.
	public void Prepare()
	{
		if (_writer is not null)
		{
			return;
		}

		var folder = Path.Combine(source, OrganizeService.StateFolderName);
		new PhysicalFileSystem().CreateDirectory(folder);
		var path = Path.Combine(folder, $"manifest-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");
		_writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
		_writer.AutoFlush = true;
		_writer.WriteLine(Manifest.Header);
		FilePath = path;
	}

	public void Record(ManifestEntry entry)
	{
		lock (_gate)
		{
			try
			{
				_writer!.WriteLine(Manifest.Row(entry));
			}
			catch (IOException ex)
			{
				throw new IOException($"Could not record completed action {Manifest.Row(entry)} in {FilePath}", ex);
			}
		}
	}

	public void Dispose()
	{
		_writer?.Dispose();
	}
}
