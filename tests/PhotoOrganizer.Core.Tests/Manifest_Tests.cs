using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class Manifest_Tests
{
	[Fact]
	public void RoundTrips_GivenPathsWithCommasAndQuotes()
	{
		var entries = new List<ManifestEntry>
		{
			new(Manifest.MoveAction, @"C:\src\a, ""odd"" name.jpg", @"C:\src\Photos\2021\05\a, ""odd"" name.jpg"),
			new(Manifest.DupeAction, @"C:\src\Photos\b.jpg", @"C:\src\Photos\b-dupe.jpg"),
			new(Manifest.RemoveDirectoryAction, @"C:\src\empty", null),
		};

		var parsed = Manifest.Parse(Manifest.Serialize(entries));

		parsed.ShouldBe(entries);
	}

	[Fact]
	public void Parse_RejectsTruncatedPath()
	{
		Should.Throw<FormatException>(() => Manifest.Parse("\"move\",\"C:\\a.jpg\",\"C:\\b.jpg"));
	}

	[Fact]
	public void Parse_IgnoresHeaderAndBlankLines()
	{
		var content = "action,source,destination\r\n\r\n\"move\",\"C:\\a.jpg\",\"C:\\b.jpg\"\r\n";

		var parsed = Manifest.Parse(content);

		parsed.ShouldBe([new ManifestEntry("move", @"C:\a.jpg", @"C:\b.jpg")]);
	}
}
