using System.Text.RegularExpressions;

namespace PhotoOrganizer.Core;

/// <summary>
/// Extracts a capture date embedded in a file name (IMG_20210510_123456,
/// IMG-20200101-WA0001, Screenshot 2023-04-11, …). More reliable than file
/// dates, which usually reflect when the file was last copied.
/// </summary>
public static partial class FilenameDateParser
{
	public static DateTime? TryParse(string fileName)
	{
		foreach (Match match in DatePattern().Matches(fileName))
		{
			var year = int.Parse(match.Groups[1].Value);
			var month = int.Parse(match.Groups[3].Value);
			var day = int.Parse(match.Groups[4].Value);

			if (day > DateTime.DaysInMonth(year, month))
			{
				continue;
			}

			var date = new DateTime(year, month, day);
			var rest = fileName[(match.Index + match.Length)..];
			var time = TimePattern().Match(rest);

			if (time.Success)
			{
				date = date
					.AddHours(int.Parse(time.Groups[1].Value))
					.AddMinutes(int.Parse(time.Groups[2].Value))
					.AddSeconds(int.Parse(time.Groups[3].Value));
			}

			return date;
		}

		return null;
	}

	[GeneratedRegex(@"(?<!\d)(19[0-9]{2}|20[0-9]{2})([-_.]?)(0[1-9]|1[0-2])\2(0[1-9]|[12][0-9]|3[01])(?!\d)")]
	private static partial Regex DatePattern();

	[GeneratedRegex(@"^[-_. T]?([01][0-9]|2[0-3])[-_.]?([0-5][0-9])[-_.]?([0-5][0-9])(?:[0-9]{3})?(?!\d)")]
	private static partial Regex TimePattern();
}
