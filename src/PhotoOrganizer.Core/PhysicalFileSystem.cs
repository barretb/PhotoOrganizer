namespace PhotoOrganizer.Core;

public sealed class PhysicalFileSystem : IFileSystem
{
	// Include hidden/system files and cloud placeholders (which carry the reparse
	// attribute); skip nothing at the entry level and tolerate inaccessible folders.
	private static readonly EnumerationOptions Flat = new()
	{
		IgnoreInaccessible = true,
		AttributesToSkip = FileAttributes.None,
	};

	public IEnumerable<string> EnumerateFiles(string root, bool recurse)
	{
		foreach (var file in Directory.EnumerateFiles(root, "*", Flat))
		{
			yield return file;
		}

		if (!recurse)
		{
			yield break;
		}

		foreach (var directory in EnumerateDirectories(root, true))
		{
			foreach (var file in Directory.EnumerateFiles(directory, "*", Flat))
			{
				yield return file;
			}
		}
	}

	public IEnumerable<string> EnumerateDirectories(string root, bool recurse)
	{
		// Reparse-point directories (junctions, symlinks) are never yielded or
		// descended into: following one could carry the run outside the source tree.
		var pending = new Queue<string>();
		pending.Enqueue(root);

		while (pending.Count > 0)
		{
			var current = pending.Dequeue();

			foreach (var directory in Directory.EnumerateDirectories(current, "*", Flat))
			{
				if (IsReparsePoint(directory))
				{
					continue;
				}

				yield return directory;

				if (recurse)
				{
					pending.Enqueue(directory);
				}
			}
		}
	}

	public bool FileExists(string path)
	{
		return File.Exists(path);
	}

	public bool DirectoryExists(string path)
	{
		return Directory.Exists(path);
	}

	public void CreateDirectory(string path)
	{
		Directory.CreateDirectory(path);
	}

	public void MoveFile(string sourcePath, string destinationPath)
	{
		// File.Move without the overwrite flag throws if the destination exists.
		File.Move(sourcePath, destinationPath);
	}

	public void DeleteDirectory(string path)
	{
		Directory.Delete(path, recursive: false);
	}

	public DateTime GetCreationTime(string path)
	{
		return File.GetCreationTime(path);
	}

	public DateTime GetLastWriteTime(string path)
	{
		return File.GetLastWriteTime(path);
	}

	public long GetFileSize(string path)
	{
		return new FileInfo(path).Length;
	}

	public string ComputeFileHash(string path, long? maxBytes)
	{
		using var stream = File.OpenRead(path);
		var hash = new System.IO.Hashing.XxHash128();
		var buffer = new byte[81920];
		var remaining = maxBytes ?? long.MaxValue;
		int read;

		while (remaining > 0 && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining))) > 0)
		{
			hash.Append(buffer.AsSpan(0, read));
			remaining -= read;
		}

		return Convert.ToHexString(hash.GetCurrentHash());
	}

	private static bool IsReparsePoint(string directory)
	{
		try
		{
			return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
		}
		catch
		{
			// If attributes cannot be read, err on the side of not entering it.
			return true;
		}
	}
}
