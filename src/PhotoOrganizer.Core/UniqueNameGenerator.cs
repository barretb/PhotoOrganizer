namespace PhotoOrganizer.Core;

public static class UniqueNameGenerator
{
	public static string MakeUnique(string desiredPath, Func<string, bool> exists)
	{
		if (!exists(desiredPath))
		{
			return desiredPath;
		}

		var directory = Path.GetDirectoryName(desiredPath) ?? string.Empty;
		var name = Path.GetFileNameWithoutExtension(desiredPath);
		var extension = Path.GetExtension(desiredPath);

		for (var counter = 2; ; counter++)
		{
			var candidate = Path.Combine(directory, $"{name}-{counter}{extension}");

			if (!exists(candidate))
			{
				return candidate;
			}
		}
	}

	public static string AppendSuffix(string path, string suffix)
	{
		var directory = Path.GetDirectoryName(path) ?? string.Empty;
		var name = Path.GetFileNameWithoutExtension(path);
		var extension = Path.GetExtension(path);

		return Path.Combine(directory, $"{name}{suffix}{extension}");
	}
}
