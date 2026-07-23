using System.Text;

namespace PhotoOrganizer.Core;

/// <summary>CSV serialization of a run's mutations, for auditing and undo.</summary>
public static class Manifest
{
	public const string MoveAction = "move";
	public const string DupeAction = "dupe";
	public const string RemoveDirectoryAction = "rmdir";

	public static string Serialize(IEnumerable<ManifestEntry> entries)
	{
		var builder = new StringBuilder();
		builder.AppendLine("action,source,destination");

		foreach (var entry in entries)
		{
			builder.AppendLine($"{Quote(entry.Action)},{Quote(entry.Source)},{Quote(entry.Destination ?? string.Empty)}");
		}

		return builder.ToString();
	}

	public static List<ManifestEntry> Parse(string content)
	{
		var entries = new List<ManifestEntry>();

		foreach (var line in content.Split('\n'))
		{
			var trimmed = line.TrimEnd('\r');

			if (trimmed.Length == 0 || trimmed.StartsWith("action,", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			var fields = ParseCsvLine(trimmed);

			if (fields.Count >= 2)
			{
				var destination = fields.Count >= 3 && fields[2].Length > 0 ? fields[2] : null;
				entries.Add(new ManifestEntry(fields[0], fields[1], destination));
			}
		}

		return entries;
	}

	private static string Quote(string value)
	{
		return "\"" + value.Replace("\"", "\"\"") + "\"";
	}

	private static List<string> ParseCsvLine(string line)
	{
		var fields = new List<string>();
		var current = new StringBuilder();
		var inQuotes = false;

		for (var i = 0; i < line.Length; i++)
		{
			var c = line[i];

			if (inQuotes)
			{
				if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
				{
					current.Append('"');
					i++;
				}
				else if (c == '"')
				{
					inQuotes = false;
				}
				else
				{
					current.Append(c);
				}
			}
			else if (c == '"')
			{
				inQuotes = true;
			}
			else if (c == ',')
			{
				fields.Add(current.ToString());
				current.Clear();
			}
			else
			{
				current.Append(c);
			}
		}

		fields.Add(current.ToString());
		return fields;
	}
}
