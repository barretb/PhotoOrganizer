namespace PhotoOrganizer.Core;

public sealed class PhysicalFileSystem : IFileSystem
{
	// Include hidden/system files and cloud placeholders (which carry the reparse
	// attribute); skip nothing at the entry level and tolerate inaccessible folders.
	private static readonly EnumerationOptions _flat = new()
	{
		IgnoreInaccessible = true,
		AttributesToSkip = FileAttributes.None,
	};

	public IEnumerable<string> EnumerateFiles(string root, bool recurse)
	{
		EnsureSafeDirectory(root);
		foreach (var file in Directory.EnumerateFiles(root, "*", _flat))
		{
			yield return file;
		}

		if (!recurse)
		{
			yield break;
		}

		foreach (var directory in EnumerateDirectories(root, true))
		{
			foreach (var file in Directory.EnumerateFiles(directory, "*", _flat))
			{
				yield return file;
			}
		}
	}

	public IEnumerable<string> EnumerateDirectories(string root, bool recurse, bool includeLinks = false)
	{
		// Cleanup needs to see directory links when testing emptiness. Never enter them.
		EnsureSafeDirectory(root);
		var pending = new Queue<string>();
		pending.Enqueue(root);

		while (pending.Count > 0)
		{
			var current = pending.Dequeue();

			foreach (var directory in Directory.EnumerateDirectories(current, "*", _flat))
			{
				var isLink = IsReparsePoint(directory);
				if (!isLink || includeLinks)
				{
					yield return directory;
				}

				if (recurse && !isLink)
				{
					pending.Enqueue(directory);
				}
			}
		}
	}

	public void EnsureSafeDirectory(string path)
	{
		// Inspect from the top down so even the attribute lookup does not traverse a link.
		var directory = new DirectoryInfo(path);
		if (directory.Parent is { } parent)
		{
			EnsureSafeDirectory(parent.FullName);
		}

		FileAttributes attributes;
		try
		{
			attributes = File.GetAttributes(directory.FullName);
		}
		catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
		{
			return; // A missing component can be created later.
		}

		if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
		{
			throw new IOException($"Expected a directory without junctions or symbolic links: {path}");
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
		EnsureSafeDirectory(path);
		Directory.CreateDirectory(path);
	}

	public void MoveFile(string sourcePath, string destinationPath)
	{
		// File.Move without the overwrite flag throws if the destination exists.
		EnsureSafeDirectory(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!);
		EnsureSafeDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
		File.Move(sourcePath, destinationPath);
	}

	public void DeleteDirectory(string path)
	{
		EnsureSafeDirectory(path);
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

	public bool ContentsEqual(string first, string second, CancellationToken cancellationToken)
	{
		using var left = File.OpenRead(first);
		using var right = File.OpenRead(second);
		if (left.Length != right.Length)
		{
			return false;
		}

		Span<byte> a = stackalloc byte[8192];
		Span<byte> b = stackalloc byte[8192];
		int count;
		while ((count = left.Read(a)) > 0)
		{
			cancellationToken.ThrowIfCancellationRequested();
			right.ReadExactly(b[..count]);
			if (!a[..count].SequenceEqual(b[..count]))
			{
				return false;
			}
		}

		return right.ReadByte() == -1;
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
