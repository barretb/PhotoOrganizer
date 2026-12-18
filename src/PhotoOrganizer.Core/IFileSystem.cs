namespace PhotoOrganizer.Core;

public interface IFileSystem
{
	IEnumerable<string> EnumerateFiles(string root, bool recurse);

	/// <summary>Links can be listed for emptiness checks but are never traversed.</summary>
	IEnumerable<string> EnumerateDirectories(string root, bool recurse, bool includeLinks = false);

	/// <summary>Rejects links or other unsafe components, including in the parent chain.</summary>
	void EnsureSafeDirectory(string path);

	bool FileExists(string path);

	bool DirectoryExists(string path);

	void CreateDirectory(string path);

	/// <summary>Moves a file; must throw rather than overwrite an existing destination.</summary>
	void MoveFile(string sourcePath, string destinationPath);

	/// <summary>Deletes a directory non-recursively; must throw if it is not empty.</summary>
	void DeleteDirectory(string path);

	DateTime GetCreationTime(string path);

	DateTime GetLastWriteTime(string path);

	long GetFileSize(string path);

	bool ContentsEqual(string first, string second, CancellationToken cancellationToken);

	/// <summary>Hashes the first <paramref name="maxBytes"/> bytes of the file (or all of it when null).</summary>
	string ComputeFileHash(string path, long? maxBytes);
}
