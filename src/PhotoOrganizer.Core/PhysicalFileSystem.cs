namespace PhotoOrganizer.Core;

public sealed class PhysicalFileSystem : IFileSystem
{
	public IEnumerable<string> EnumerateFiles(string root, bool recurse)
	{
		return Directory.EnumerateFiles(root, "*", recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
	}

	public IEnumerable<string> EnumerateDirectories(string root, bool recurse)
	{
		return Directory.EnumerateDirectories(root, "*", recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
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
}
