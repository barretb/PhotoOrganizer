using System.Text;

namespace PhotoOrganizer.Core;

/// <summary>CSV serialization of a run's mutations, for auditing and undo.</summary>
public static class Manifest
{
	public const string MoveAction = "move";
	internal const string RollbackAction = "rollback";
	public const string DupeAction = "dupe";
	public const string RemoveDirectoryAction = "rmdir";

	internal const string Header = "action,source,destination";

	internal static string Row(ManifestEntry entry)
	{
		return $"{Quote(entry.Action)},{Quote(entry.Source)},{Quote(entry.Destination ?? string.Empty)}";
	}

	public static string Serialize(IEnumerable<ManifestEntry> entries)
	{
		var builder = new StringBuilder();
		builder.AppendLine(Header);

		foreach (var entry in entries)
		{
			builder.AppendLine(Row(entry));
		}

		return builder.ToString();
	}

	public static List<ManifestEntry> Parse(string content)
	{
		var entries = new List<ManifestEntry>();

		using var reader = new StringReader(content);
		if (!string.Equals(reader.ReadLine(), Header, StringComparison.OrdinalIgnoreCase))
		{
			throw new FormatException("Missing or invalid PhotoOrganizer manifest header.");
		}

		var lineNumber = 1;
		while (reader.ReadLine() is { } line)
		{
			lineNumber++;
			if (string.IsNullOrWhiteSpace(line))
			{
				continue;
			}

			var fields = ParseCsvLine(line);
			if (fields.Count != 3 || string.IsNullOrWhiteSpace(fields[1])
				|| fields[0] is not (MoveAction or DupeAction or RemoveDirectoryAction or RollbackAction)
				|| (fields[0] == RemoveDirectoryAction) != string.IsNullOrWhiteSpace(fields[2]))
			{
				throw new FormatException($"Invalid action or path on manifest line {lineNumber}.");
			}

			var entry = new ManifestEntry(fields[0], fields[1], fields[2].Length == 0 ? null : fields[2]);
			if (entry.Action == RollbackAction)
			{
				// Parallel groups can interleave. Cancel only the matching completed move.
				var index = entries.LastIndexOf(new ManifestEntry(MoveAction, fields[2], fields[1]));
				if (index < 0)
				{
					throw new FormatException($"Unmatched rollback on manifest line {lineNumber}.");
				}

				entries.RemoveAt(index);
			}
			else
			{
				entries.Add(entry);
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
		var closedQuote = false;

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
					closedQuote = true;
				}
				else
				{
					current.Append(c);
				}
			}
			else if (closedQuote && c != ',')
			{
				throw new FormatException("Unexpected text after quoted manifest field.");
			}
			else if (c == '"')
			{
				if (current.Length != 0)
				{
					throw new FormatException("Unexpected quote in manifest field.");
				}

				inQuotes = true;
			}
			else if (c == ',')
			{
				fields.Add(current.ToString());
				current.Clear();
				closedQuote = false;
			}
			else
			{
				current.Append(c);
			}
		}

		if (inQuotes)
		{
			throw new FormatException("Incomplete quoted field in the undo manifest.");
		}

		fields.Add(current.ToString());
		return fields;
	}
}
