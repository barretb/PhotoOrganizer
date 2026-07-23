namespace PhotoOrganizer.Core;

public interface IFileSystem
{
	IEnumerable<string> EnumerateFiles(string root, bool recurse);

	bool FileExists(string path);

	bool DirectoryExists(string path);

	void CreateDirectory(string path);

	/// <summary>Moves a file; must throw rather than overwrite an existing destination.</summary>
	void MoveFile(string sourcePath, string destinationPath);

	DateTime GetCreationTime(string path);

	DateTime GetLastWriteTime(string path);

	long GetFileSize(string path);
}
