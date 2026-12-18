using NSubstitute;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class ExcludeFilter_Tests
{
	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

	[Fact]
	public void ExcludesFile_GivenNameMatchesPattern()
	{
		var filter = new ExcludeFilter(["*.tmp"], null, _fileSystem);

		filter.IsExcluded(@"C:\src\sub\work.tmp", @"C:\src").ShouldBeTrue();
		filter.IsExcluded(@"C:\src\sub\photo.jpg", @"C:\src").ShouldBeFalse();
	}

	[Fact]
	public void ExcludesFile_GivenDirectorySegmentMatchesPattern()
	{
		var filter = new ExcludeFilter(["@eaDir", ".thumbnails"], null, _fileSystem);

		filter.IsExcluded(@"C:\src\@eaDir\thumb.jpg", @"C:\src").ShouldBeTrue();
		filter.IsExcluded(@"C:\src\album\.thumbnails\x.jpg", @"C:\src").ShouldBeTrue();
		filter.IsExcluded(@"C:\src\album\x.jpg", @"C:\src").ShouldBeFalse();
	}

	[Fact]
	public void MatchesCaseInsensitively()
	{
		var filter = new ExcludeFilter(["*.TMP"], null, _fileSystem);

		filter.IsExcluded(@"C:\src\work.tmp", @"C:\src").ShouldBeTrue();
	}

	[Fact]
	public void DoesNotMatchPatternAgainstSegmentsAboveTheRoot()
	{
		var filter = new ExcludeFilter(["src"], null, _fileSystem);

		filter.IsExcluded(@"C:\src\photo.jpg", @"C:\src").ShouldBeFalse();
	}

	[Fact]
	public void ExcludesFile_GivenSmallerThanMinSize()
	{
		_fileSystem.GetFileSize(@"C:\src\tiny.jpg").Returns(100);
		_fileSystem.GetFileSize(@"C:\src\big.jpg").Returns(50_000);
		var filter = new ExcludeFilter([], 10_240, _fileSystem);

		filter.IsExcluded(@"C:\src\tiny.jpg", @"C:\src").ShouldBeTrue();
		filter.IsExcluded(@"C:\src\big.jpg", @"C:\src").ShouldBeFalse();
	}

	[Fact]
	public void ReportsFailure_GivenSizeCannotBeRead()
	{
		_fileSystem.GetFileSize(@"C:\src\gone.jpg").Returns(_ => throw new IOException("gone"));
		var filter = new ExcludeFilter([], 10_240, _fileSystem);

		Should.Throw<IOException>(() => filter.IsExcluded(@"C:\src\gone.jpg", @"C:\src"));
	}

	[Fact]
	public void ExcludesNothing_GivenNoPatternsAndNoMinSize()
	{
		var filter = new ExcludeFilter([], null, _fileSystem);

		filter.IsExcluded(@"C:\src\anything.jpg", @"C:\src").ShouldBeFalse();
		_fileSystem.DidNotReceiveWithAnyArgs().GetFileSize(default!);
	}
}
