using System.IO.Enumeration;

namespace PhotoOrganizer.Core;

/// <summary>
/// Decides whether a file is excluded from organizing: glob patterns are matched
/// case-insensitively against the file name and every directory segment below the
/// source root; MinFileSize (bytes) excludes smaller files.
/// </summary>
public sealed class ExcludeFilter(IReadOnlyList<string> patterns, long? minFileSize, IFileSystem fileSystem, string? activeLog = null)
{
	private readonly IReadOnlyList<string> _patterns = patterns;
	private readonly long? _minFileSize = minFileSize;
	private readonly IFileSystem _fileSystem = fileSystem;

	public bool MatchesPath(string path, string root)
	{
		if (string.Equals(path, activeLog, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		if (_patterns.Count > 0)
		{
			var relative = path.Length > root.Length && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
				? path[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
				: Path.GetFileName(path);

			foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
			{
				foreach (var pattern in _patterns)
				{
					if (FileSystemName.MatchesSimpleExpression(pattern, segment, ignoreCase: true))
					{
						return true;
					}
				}
			}
		}

		return false;
	}

	public bool IsExcluded(string path, string root, long? knownSize = null)
	{
		if (MatchesPath(path, root))
		{
			return true;
		}

		if (_minFileSize is { } minSize)
		{
			try
			{
				return (knownSize ?? _fileSystem.GetFileSize(path)) < minSize;
			}
			catch
			{
				// Unreadable size: include the file and let per-file handling report it.
			}
		}

		return false;
	}
}
