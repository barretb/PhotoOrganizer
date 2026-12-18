using NSubstitute;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class DuplicateFinder_Tests
{
	private const string _root = @"C:\src";
	private const string _photosRoot = @"C:\src\Photos";
	private const string _videosRoot = @"C:\src\Videos";

	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
	private readonly IMetadataReader _reader = Substitute.For<IMetadataReader>();

	public DuplicateFinder_Tests()
	{
		_fileSystem.ContentsEqual(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
		_fileSystem.DirectoryExists(_photosRoot).Returns(true);
		_fileSystem.DirectoryExists(_videosRoot).Returns(true);
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([]);
		_fileSystem.EnumerateFiles(_videosRoot, true).Returns([]);
	}

	private DuplicateFinder CreateSut()
	{
		return new DuplicateFinder(_fileSystem, _reader);
	}

	private void SetupPhoto(string path, long size, int? width, int? height, DateTime fileDate)
	{
		_fileSystem.GetFileSize(path).Returns(size);
		_fileSystem.GetCreationTime(path).Returns(fileDate);
		_fileSystem.GetLastWriteTime(path).Returns(fileDate);
		_reader.Read(path, MediaCategory.Photo).Returns(new MediaMetadata(null, width, height, null));
	}

	private void SetupVideo(string path, long size, int? width, int? height, TimeSpan? duration, DateTime fileDate)
	{
		_fileSystem.GetFileSize(path).Returns(size);
		_fileSystem.GetCreationTime(path).Returns(fileDate);
		_fileSystem.GetLastWriteTime(path).Returns(fileDate);
		_reader.Read(path, MediaCategory.Video).Returns(new MediaMetadata(null, width, height, duration));
	}

	[Fact]
	public void GroupsPlannedMoveWithExistingFile_GivenDryRun()
	{
		var existing = @"C:\src\Photos\2020\01\a.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([existing]);
		SetupPhoto(existing, 1000, 640, 480, new DateTime(2020, 1, 1));

		var looseSource = @"C:\src\loose.jpg";
		SetupPhoto(looseSource, 1000, 640, 480, new DateTime(2020, 6, 1));
		var planned = new[]
		{
			new FileAction(looseSource, @"C:\src\Photos\2020\06\loose.jpg", FileActionType.Moved, MediaCategory.Photo),
		};

		var results = CreateSut().FlagDuplicates(_root, dryRun: true, planned, null, null, null, CancellationToken.None);

		results.Single().SourcePath.ShouldBe(@"C:\src\Photos\2020\06\loose.jpg");
		results.Single().DestinationPath.ShouldBe(@"C:\src\Photos\2020\06\loose-dupe.jpg");
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void GroupsTwoPlannedMoves_GivenDryRun()
	{
		var sourceA = @"C:\src\x.jpg";
		var sourceB = @"C:\src\sub\x2.jpg";
		SetupPhoto(sourceA, 1000, 640, 480, new DateTime(2021, 1, 1));
		SetupPhoto(sourceB, 1000, 640, 480, new DateTime(2021, 2, 1));
		var planned = new[]
		{
			new FileAction(sourceA, @"C:\src\Photos\2021\01\x.jpg", FileActionType.Moved, MediaCategory.Photo),
			new FileAction(sourceB, @"C:\src\Photos\2021\02\x2.jpg", FileActionType.Moved, MediaCategory.Photo),
		};

		var results = CreateSut().FlagDuplicates(_root, dryRun: true, planned, null, null, null, CancellationToken.None);

		results.Single().SourcePath.ShouldBe(@"C:\src\Photos\2021\02\x2.jpg");
		results.Single().DestinationPath.ShouldBe(@"C:\src\Photos\2021\02\x2-dupe.jpg");
	}

	[Fact]
	public void IgnoresPlannedMovesToOtherFolder_GivenDryRun()
	{
		var planned = new[]
		{
			new FileAction(@"C:\src\a.txt", @"C:\src\Other\a.txt", FileActionType.Moved, MediaCategory.Unknown),
			new FileAction(@"C:\src\b.txt", @"C:\src\Other\b.txt", FileActionType.Moved, MediaCategory.Unknown),
		};

		var results = CreateSut().FlagDuplicates(_root, dryRun: true, planned, null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void RenamesAllButOldest_GivenIdenticalSignatures()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\02\b.jpg";
		var c = @"C:\src\Photos\2021\03\c.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b, c]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 2, 1));
		SetupPhoto(c, 1000, 640, 480, new DateTime(2021, 3, 1));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.Count.ShouldBe(2);
		_fileSystem.DidNotReceive().MoveFile(a, Arg.Any<string>());
		_fileSystem.Received().MoveFile(b, @"C:\src\Photos\2020\02\b-dupe.jpg");
		_fileSystem.Received().MoveFile(c, @"C:\src\Photos\2021\03\c-dupe.jpg");
	}

	[Fact]
	public void DoesNotGroup_GivenDifferentDimensions()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 800, 600, new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void DoesNotGroup_GivenDifferentDurations()
	{
		var a = @"C:\src\Videos\2020\01\a.mp4";
		var b = @"C:\src\Videos\2020\01\b.mp4";
		_fileSystem.EnumerateFiles(_videosRoot, true).Returns([a, b]);
		SetupVideo(a, 5000, 1920, 1080, TimeSpan.FromSeconds(10), new DateTime(2020, 1, 1));
		SetupVideo(b, 5000, 1920, 1080, TimeSpan.FromSeconds(20), new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void DoesNotGroupUnreadableWithReadable_GivenSameSize()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, null, null, new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void GroupsFilesWithoutDimensions_GivenIdenticalContent()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, null, null, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, null, null, new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.Single().SourcePath.ShouldBe(b);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void DoesNotFlagDifferentBytesWithoutDimensions_EvenWithHashCollision(bool sameHash)
	{
		var a = @"C:\src\Photos\a.jpg";
		var b = @"C:\src\Photos\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, null, null, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, null, null, new DateTime(2020, 1, 2));
		_fileSystem.ComputeFileHash(a, Arg.Any<long?>()).Returns("A");
		_fileSystem.ComputeFileHash(b, Arg.Any<long?>()).Returns(sameHash ? "A" : "B");
		_fileSystem.ContentsEqual(a, b, CancellationToken.None).Returns(false);

		CreateSut().FlagDuplicates(_root, false, [], null, null, null, CancellationToken.None).ShouldBeEmpty();
		_fileSystem.Received(sameHash ? 1 : 0).ContentsEqual(a, b, CancellationToken.None);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void ExcludesAlreadyFlaggedFiles_GivenDupeSuffix()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\a-dupe.jpg";
		var c = @"C:\src\Photos\2020\01\a-dupe-2.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b, c]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 2));
		SetupPhoto(c, 1000, 640, 480, new DateTime(2020, 1, 3));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void UsesDupeTwoSuffix_GivenDupeNameTaken()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 2));
		_fileSystem.FileExists(@"C:\src\Photos\2020\01\b-dupe.jpg").Returns(true);

		CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		_fileSystem.Received().MoveFile(b, @"C:\src\Photos\2020\01\b-dupe-2.jpg");
	}

	[Fact]
	public void DoesNotReadMetadata_GivenNoSizeCollisions()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 2000, 640, 480, new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
		_reader.DidNotReceiveWithAnyArgs().Read(default!, default);
	}

	[Fact]
	public void DoesNotFlag_GivenSameSignatureButDifferentContent()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 2));
		_fileSystem.ComputeFileHash(a, Arg.Any<long?>()).Returns("AAA");
		_fileSystem.ComputeFileHash(b, Arg.Any<long?>()).Returns("BBB");

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void DoesNotFlag_GivenSamePartialHashButDifferentFullHash()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 2));
		_fileSystem.ComputeFileHash(Arg.Any<string>(), 64 * 1024L).Returns("SAME");
		_fileSystem.ComputeFileHash(a, null).Returns("FULL-A");
		_fileSystem.ComputeFileHash(b, null).Returns("FULL-B");

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void DoesNotFlag_GivenFileCannotBeHashed()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 2));
		_fileSystem.ComputeFileHash(a, Arg.Any<long?>()).Returns(_ => throw new IOException("locked"));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void DoesNotGroupVideoMissingDuration_WithReadableVideo()
	{
		var a = @"C:\src\Videos\2020\01\a.mp4";
		var b = @"C:\src\Videos\2020\01\b.mp4";
		_fileSystem.EnumerateFiles(_videosRoot, true).Returns([a, b]);
		SetupVideo(a, 5000, 1920, 1080, TimeSpan.FromSeconds(10), new DateTime(2020, 1, 1));
		SetupVideo(b, 5000, 1920, 1080, null, new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.ShouldBeEmpty();
	}

	[Fact]
	public void SkipsFileAndContinues_GivenSizeUnreadable()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		var c = @"C:\src\Photos\2020\01\c.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b, c]);
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(c, 1000, 640, 480, new DateTime(2020, 1, 2));
		_fileSystem.GetFileSize(a).Returns(_ => throw new IOException("gone"));

		var results = CreateSut().FlagDuplicates(_root, dryRun: false, [], null, null, null, CancellationToken.None);

		results.Single().SourcePath.ShouldBe(c);
	}

	[Fact]
	public void MovesDuplicateToMirroredDuplicatesPath_GivenDuplicatesRoot()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\02\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 2, 1));

		var results = CreateSut().FlagDuplicates(
			_root, dryRun: false, [], null, @"C:\src\Duplicates", null, CancellationToken.None);

		results.Single().DestinationPath.ShouldBe(@"C:\src\Duplicates\Photos\2020\02\b.jpg");
		_fileSystem.Received().CreateDirectory(@"C:\src\Duplicates\Photos\2020\02");
		_fileSystem.Received().MoveFile(b, @"C:\src\Duplicates\Photos\2020\02\b.jpg");
	}

	[Fact]
	public void PerformsNoMutations_GivenDryRun()
	{
		var a = @"C:\src\Photos\2020\01\a.jpg";
		var b = @"C:\src\Photos\2020\01\b.jpg";
		_fileSystem.EnumerateFiles(_photosRoot, true).Returns([a, b]);
		SetupPhoto(a, 1000, 640, 480, new DateTime(2020, 1, 1));
		SetupPhoto(b, 1000, 640, 480, new DateTime(2020, 1, 2));

		var results = CreateSut().FlagDuplicates(_root, dryRun: true, [], null, null, null, CancellationToken.None);

		results.Single().DestinationPath.ShouldBe(@"C:\src\Photos\2020\01\b-dupe.jpg");
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}
}
