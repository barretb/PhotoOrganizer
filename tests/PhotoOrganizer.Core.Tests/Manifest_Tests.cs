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
		Should.Throw<FormatException>(() => Manifest.Parse("action,source,destination\n\"move\",\"C:\\a.jpg\",\"C:\\b.jpg"));
	}

	[Fact]
	public void Parse_OnlyCancelsTheMatchingMoveWhenRollbacksInterleave()
	{
		var other = new ManifestEntry("move", @"C:\src\b.txt", @"C:\src\Other\b.txt");
		var csv = Manifest.Serialize([
			new("move", @"C:\src\a.jpg", @"C:\src\Photos\a.jpg"),
			other,
			new("rollback", @"C:\src\Photos\a.jpg", @"C:\src\a.jpg"),
		]);

		Manifest.Parse(csv).Single().ShouldBe(other);
	}

	[Theory]
	[InlineData("not a manifest")]
	[InlineData("action,source,destination\nrollback,a,b")]
	[InlineData("action,source,destination\nmove,\"a\"extra,b")]
	[InlineData("action,source,destination\nmove,a\"b\",c")]
	public void Parse_RejectsMalformedRecords(string content)
	{
		Should.Throw<FormatException>(() => Manifest.Parse(content));
	}

	[Fact]
	public void Parse_IgnoresHeaderAndBlankLines()
	{
		var content = "action,source,destination\r\n\r\n\"move\",\"C:\\a.jpg\",\"C:\\b.jpg\"\r\n";

		var parsed = Manifest.Parse(content);

		parsed.ShouldBe([new ManifestEntry("move", @"C:\a.jpg", @"C:\b.jpg")]);
	}
}
