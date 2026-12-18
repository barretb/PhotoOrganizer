using NSubstitute;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class UndoService_Undo_Tests
{
	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

	private UndoService CreateSut()
	{
		return new UndoService(_fileSystem);
	}

	[Fact]
	public void MovesFileBackToOriginalLocation()
	{
		var entry = new ManifestEntry(Manifest.MoveAction, @"C:\src\sub\a.jpg", @"C:\src\Photos\2021\05\a.jpg");
		_fileSystem.FileExists(@"C:\src\Photos\2021\05\a.jpg").Returns(true);

		var results = CreateSut().Undo([entry], dryRun: false, null, CancellationToken.None);

		results.Single().Success.ShouldBeTrue();
		_fileSystem.Received().CreateDirectory(@"C:\src\sub");
		_fileSystem.Received().MoveFile(@"C:\src\Photos\2021\05\a.jpg", @"C:\src\sub\a.jpg");
	}

	[Fact]
	public void SkipsEntry_GivenFileNoLongerAtDestination()
	{
		var entry = new ManifestEntry(Manifest.MoveAction, @"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg");

		var results = CreateSut().Undo([entry], dryRun: false, null, CancellationToken.None);

		results.Single().Success.ShouldBeFalse();
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void SkipsEntry_GivenOriginalLocationOccupied()
	{
		var entry = new ManifestEntry(Manifest.MoveAction, @"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg");
		_fileSystem.FileExists(Arg.Any<string>()).Returns(true);

		var results = CreateSut().Undo([entry], dryRun: false, null, CancellationToken.None);

		results.Single().Success.ShouldBeFalse();
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void BlockedIntermediatePathStillBlocksAnEquivalentSpelling()
	{
		var first = new ManifestEntry("move", @"C:\src\before.jpg", @"C:\src\Photos\copy.jpg");
		var second = new ManifestEntry("dupe", "C:/src/Photos/./copy.jpg", @"C:\src\Photos\copy-dupe.jpg");
		_fileSystem.FileExists(Arg.Any<string>()).Returns(true);
		_fileSystem.FileExists(first.Source).Returns(false);

		var results = CreateSut().Undo([first, second], false, null, CancellationToken.None);

		results.ShouldAllBe(r => !r.Success);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void RecreatesRemovedDirectory()
	{
		var entry = new ManifestEntry(Manifest.RemoveDirectoryAction, @"C:\src\emptied", null);

		var results = CreateSut().Undo([entry], dryRun: false, null, CancellationToken.None);

		results.Single().Success.ShouldBeTrue();
		_fileSystem.Received().CreateDirectory(@"C:\src\emptied");
	}

	[Fact]
	public void PerformsNoMutations_GivenDryRun()
	{
		var entries = new List<ManifestEntry>
		{
			new(Manifest.MoveAction, @"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg"),
			new(Manifest.RemoveDirectoryAction, @"C:\src\emptied", null),
		};
		_fileSystem.FileExists(@"C:\src\Photos\2021\05\a.jpg").Returns(true);

		var results = CreateSut().Undo(entries, dryRun: true, null, CancellationToken.None);

		results.ShouldAllBe(r => r.Success);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
		_fileSystem.DidNotReceiveWithAnyArgs().CreateDirectory(default!);
	}

	[Theory]
	[InlineData("move", @"relative\a.jpg", @"C:\src\Photos\a.jpg")]
	[InlineData("move", @"C:\src\a.jpg", @"relative\Photos\a.jpg")]
	[InlineData("rmdir", @"relative\emptied", null)]
	[InlineData("rmdir", @"\rooted", null)]
	[InlineData("move", @"C:relative.jpg", @"C:\src\Photos\a.jpg")]
	[InlineData("dupe", @"C:\src\Photos\a.jpg", @"\rooted.jpg")]
	public void RejectsEntry_GivenRelativePath(string action, string source, string? destination)
	{
		_fileSystem.FileExists(Arg.Any<string>()).Returns(true);

		var results = CreateSut().Undo([new ManifestEntry(action, source, destination)], dryRun: false, null, CancellationToken.None);

		results.Single().Success.ShouldBeFalse();
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
		_fileSystem.DidNotReceiveWithAnyArgs().CreateDirectory(default!);
	}

	[Fact]
	public void RejectsEntry_GivenUnknownAction()
	{
		var results = CreateSut().Undo([new ManifestEntry("shred", @"C:\src\a.jpg", null)], dryRun: false, null, CancellationToken.None);

		results.Single().Success.ShouldBeFalse();
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void ContinuesAfterFailure_GivenMoveThrows()
	{
		var entries = new List<ManifestEntry>
		{
			new(Manifest.MoveAction, @"C:\src\a.jpg", @"C:\src\Photos\a.jpg"),
			new(Manifest.MoveAction, @"C:\src\b.jpg", @"C:\src\Photos\b.jpg"),
		};
		_fileSystem.FileExists(@"C:\src\Photos\a.jpg").Returns(true);
		_fileSystem.FileExists(@"C:\src\Photos\b.jpg").Returns(true);
		_fileSystem.When(f => f.MoveFile(@"C:\src\Photos\b.jpg", @"C:\src\b.jpg")).Throw(new IOException("locked"));

		var results = CreateSut().Undo(entries, dryRun: false, null, CancellationToken.None);

		results.Count.ShouldBe(2);
		results.Count(r => r.Success).ShouldBe(1);
	}
}
