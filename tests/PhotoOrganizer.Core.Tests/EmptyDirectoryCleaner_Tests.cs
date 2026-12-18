using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class EmptyDirectoryCleaner_Tests
{
	private const string _root = @"C:\src";

	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

	private EmptyDirectoryCleaner CreateSut()
	{
		return new EmptyDirectoryCleaner(_fileSystem);
	}

	private void SetupDirectory(string path, string[] files, string[] subdirectories)
	{
		_fileSystem.EnumerateFiles(path, false).Returns(files);
		_fileSystem.EnumerateDirectories(path, false, includeLinks: true).Returns(subdirectories);
	}

	[Fact]
	public void RemovesEmptyLeafDirectory()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\empty"]);
		SetupDirectory(@"C:\src\empty", [], []);

		var removed = CreateSut().RemoveEmptyDirectories(_root, null, CancellationToken.None);

		removed.ShouldBe([@"C:\src\empty"]);
		_fileSystem.Received().DeleteDirectory(@"C:\src\empty");
	}

	[Fact]
	public void KeepsDirectory_GivenItContainsAFile()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\full"]);
		SetupDirectory(@"C:\src\full", [@"C:\src\full\keep.txt"], []);

		var removed = CreateSut().RemoveEmptyDirectories(_root, null, CancellationToken.None);

		removed.ShouldBeEmpty();
		_fileSystem.DidNotReceiveWithAnyArgs().DeleteDirectory(default!);
	}

	[Fact]
	public void RemovesParent_GivenOnlyChildWasRemoved()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\parent", @"C:\src\parent\child"]);
		SetupDirectory(@"C:\src\parent", [], [@"C:\src\parent\child"]);
		SetupDirectory(@"C:\src\parent\child", [], []);

		var removed = CreateSut().RemoveEmptyDirectories(_root, null, CancellationToken.None);

		removed.ShouldBe([@"C:\src\parent\child", @"C:\src\parent"], ignoreOrder: true);
	}

	[Fact]
	public void NeverRemovesRoot_GivenRootIsEmpty()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([]);
		SetupDirectory(_root, [], []);

		var removed = CreateSut().RemoveEmptyDirectories(_root, null, CancellationToken.None);

		removed.ShouldBeEmpty();
		_fileSystem.DidNotReceiveWithAnyArgs().DeleteDirectory(default!);
	}

	[Fact]
	public void PredictsEmptyLeaf_GivenAllItsFilesArePlannedToMove()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\sub"]);
		SetupDirectory(@"C:\src\sub", [@"C:\src\sub\a.jpg"], []);
		var moving = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\src\sub\a.jpg" };

		var predicted = CreateSut().PredictEmptyDirectories(_root, moving, null, CancellationToken.None);

		predicted.ShouldBe([@"C:\src\sub"]);
		_fileSystem.DidNotReceiveWithAnyArgs().DeleteDirectory(default!);
	}

	[Fact]
	public void DoesNotPredict_GivenAFileRemains()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\sub"]);
		SetupDirectory(@"C:\src\sub", [@"C:\src\sub\a.jpg", @"C:\src\sub\keep.txt"], []);
		var moving = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\src\sub\a.jpg" };

		var predicted = CreateSut().PredictEmptyDirectories(_root, moving, null, CancellationToken.None);

		predicted.ShouldBeEmpty();
	}

	[Fact]
	public void PredictsParent_GivenOnlyChildIsPredictedEmpty()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\parent", @"C:\src\parent\child"]);
		SetupDirectory(@"C:\src\parent", [], [@"C:\src\parent\child"]);
		SetupDirectory(@"C:\src\parent\child", [@"C:\src\parent\child\a.jpg"], []);
		var moving = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\src\parent\child\a.jpg" };

		var predicted = CreateSut().PredictEmptyDirectories(_root, moving, null, CancellationToken.None);

		predicted.ShouldBe([@"C:\src\parent\child", @"C:\src\parent"], ignoreOrder: true);
	}

	[Fact]
	public void ContinuesWithRemainingDirectories_GivenDeleteThrows()
	{
		_fileSystem.EnumerateDirectories(_root, true).Returns([@"C:\src\locked", @"C:\src\empty"]);
		SetupDirectory(@"C:\src\locked", [], []);
		SetupDirectory(@"C:\src\empty", [], []);
		_fileSystem.When(f => f.DeleteDirectory(@"C:\src\locked")).Throw(new IOException("locked"));

		var removed = CreateSut().RemoveEmptyDirectories(_root, null, CancellationToken.None);

		removed.ShouldBe([@"C:\src\empty"]);
	}
}
