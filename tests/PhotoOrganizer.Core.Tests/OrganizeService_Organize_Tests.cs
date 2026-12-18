using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class OrganizeService_Organize_Tests
{
	private const string _source = @"C:\src";

	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
	private readonly IMetadataReader _reader = Substitute.For<IMetadataReader>();

	private OrganizeService CreateSut()
	{
		return new OrganizeService(_fileSystem, _reader);
	}

	/// <summary>
	/// Mirrors the service's enumeration strategy: top-level files come from a
	/// non-recursive scan of the source; recursion happens per top-level directory.
	/// </summary>
	private void SetupFiles(bool recurse, params string[] files)
	{
		var topLevel = files.Where(f => Path.GetDirectoryName(f) == _source).ToArray();
		_fileSystem.EnumerateFiles(_source, false).Returns(topLevel);

		if (!recurse)
		{
			return;
		}

		var byTopDirectory = files
			.Where(f => Path.GetDirectoryName(f) != _source)
			.GroupBy(GetTopLevelDirectory)
			.ToList();

		_fileSystem.EnumerateDirectories(_source, false).Returns(byTopDirectory.Select(g => g.Key).ToArray());

		foreach (var group in byTopDirectory)
		{
			_fileSystem.EnumerateFiles(group.Key, true).Returns(group.ToArray());
		}
	}

	private static string GetTopLevelDirectory(string file)
	{
		var relative = file.Substring(_source.Length + 1);
		return Path.Combine(_source, relative.Split(Path.DirectorySeparatorChar)[0]);
	}

	private void SetupTakenAt(string path, MediaCategory category, DateTime takenAt)
	{
		_reader.Read(path, category).Returns(new MediaMetadata(takenAt, null, null, null));
	}

	[Fact]
	public void MovesPhotoToDatedFolder_GivenMetadataDate()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().ShouldBe(new FileAction(@"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg", FileActionType.Moved, MediaCategory.Photo));
		_fileSystem.Received().CreateDirectory(@"C:\src\Photos\2021\05");
		_fileSystem.Received().MoveFile(@"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg");
	}

	[Fact]
	public void MovesVideoToDatedFolder_GivenMetadataDate()
	{
		SetupFiles(false, @"C:\src\clip.mp4");
		SetupTakenAt(@"C:\src\clip.mp4", MediaCategory.Video, new DateTime(2019, 12, 31));

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().DestinationPath.ShouldBe(@"C:\src\Videos\2019\12\clip.mp4");
		_fileSystem.Received().MoveFile(@"C:\src\clip.mp4", @"C:\src\Videos\2019\12\clip.mp4");
	}

	[Fact]
	public void MovesUnknownFileToFlatOtherFolder()
	{
		SetupFiles(false, @"C:\src\notes.txt");

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().ShouldBe(new FileAction(@"C:\src\notes.txt", @"C:\src\Other\notes.txt", FileActionType.Moved, MediaCategory.Unknown));
		_fileSystem.Received().MoveFile(@"C:\src\notes.txt", @"C:\src\Other\notes.txt");
		_reader.DidNotReceiveWithAnyArgs().Read(default!, default);
	}

	[Fact]
	public void DoesNotEnumerateOutputFolders_GivenRecurse()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([]);
		_fileSystem.EnumerateDirectories(_source, false).Returns(
			[@"C:\src\Photos", @"C:\src\Videos", @"C:\src\Other", @"C:\src\sub"]);
		_fileSystem.EnumerateFiles(@"C:\src\sub", true).Returns([@"C:\src\sub\a.jpg"]);
		SetupTakenAt(@"C:\src\sub\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: true, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().SourcePath.ShouldBe(@"C:\src\sub\a.jpg");
		_fileSystem.DidNotReceive().EnumerateFiles(@"C:\src\Photos", true);
		_fileSystem.DidNotReceive().EnumerateFiles(@"C:\src\Videos", true);
		_fileSystem.DidNotReceive().EnumerateFiles(@"C:\src\Other", true);
	}

	[Fact]
	public void SkipsFile_GivenEnumerationStillYieldsAnOutputFile()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([@"C:\src\Photos\2020\01\x.jpg"]);

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().Type.ShouldBe(FileActionType.Skipped);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void RenamesWithNumericSuffix_GivenDestinationExists()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));
		_fileSystem.FileExists(@"C:\src\Photos\2021\05\a.jpg").Returns(true);

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().Type.ShouldBe(FileActionType.MovedRenamed);
		_fileSystem.Received().MoveFile(@"C:\src\a.jpg", @"C:\src\Photos\2021\05\a-2.jpg");
	}

	[Fact]
	public void PlansDistinctNames_GivenTwoSourcesWithSameName_InDryRun()
	{
		SetupFiles(true, @"C:\src\a.jpg", @"C:\src\sub\a.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));
		SetupTakenAt(@"C:\src\sub\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 11));

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: true, DryRun: true), null, CancellationToken.None).Actions;

		results[0].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.jpg");
		results[1].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a-2.jpg");
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
		_fileSystem.DidNotReceiveWithAnyArgs().CreateDirectory(default!);
	}

	[Fact]
	public void AssignsSuffixesInEnumerationOrder_GivenParallelProcessing()
	{
		var files = Enumerable.Range(1, 8)
			.Select(i => Path.Combine(_source, $"sub{i}", "a.jpg"))
			.ToArray();
		SetupFiles(true, files);

		foreach (var file in files)
		{
			SetupTakenAt(file, MediaCategory.Photo, new DateTime(2021, 5, 10));
		}

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: true, DryRun: true), null, CancellationToken.None).Actions;

		results[0].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.jpg");

		for (var i = 1; i < files.Length; i++)
		{
			results[i].SourcePath.ShouldBe(files[i]);
			results[i].DestinationPath.ShouldBe($@"C:\src\Photos\2021\05\a-{i + 1}.jpg");
		}
	}

	[Fact]
	public void FallsBackToFileDate_GivenReaderThrows()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		_reader.Read(@"C:\src\a.jpg", MediaCategory.Photo).Throws(new IOException("corrupt"));
		_fileSystem.GetCreationTime(@"C:\src\a.jpg").Returns(new DateTime(2015, 3, 1));
		_fileSystem.GetLastWriteTime(@"C:\src\a.jpg").Returns(new DateTime(2016, 4, 1));

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results.Single().DestinationPath.ShouldBe(@"C:\src\Photos\2015\03\a.jpg");
	}

	[Fact]
	public void ReportsFailureAndContinues_GivenMoveThrows()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\b.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));
		SetupTakenAt(@"C:\src\b.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));
		_fileSystem.When(f => f.MoveFile(@"C:\src\a.jpg", Arg.Any<string>()))
			.Throw(new IOException("locked"));

		var results = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None).Actions;

		results[0].Type.ShouldBe(FileActionType.Failed);
		results[0].Error.ShouldNotBeNull();
		results[1].Type.ShouldBe(FileActionType.Moved);
	}

	[Fact]
	public void MovesOrganizedFileToCorrectDatedFolder_GivenReprocess()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([]);
		_fileSystem.DirectoryExists(@"C:\src\Photos").Returns(true);
		_fileSystem.EnumerateFiles(@"C:\src\Photos", true).Returns([@"C:\src\Photos\2020\01\a.jpg"]);
		SetupTakenAt(@"C:\src\Photos\2020\01\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, ReprocessOrganized: true);
		var results = CreateSut().Organize(options, null, CancellationToken.None).Actions;

		results.Single().DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.jpg");
		_fileSystem.Received().MoveFile(@"C:\src\Photos\2020\01\a.jpg", @"C:\src\Photos\2021\05\a.jpg");
	}

	[Fact]
	public void SkipsOrganizedFile_GivenAlreadyInCorrectFolder_WhenReprocessing()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([]);
		_fileSystem.DirectoryExists(@"C:\src\Photos").Returns(true);
		_fileSystem.EnumerateFiles(@"C:\src\Photos", true).Returns([@"C:\src\Photos\2021\05\a.jpg"]);
		_fileSystem.FileExists(@"C:\src\Photos\2021\05\a.jpg").Returns(true);
		SetupTakenAt(@"C:\src\Photos\2021\05\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, ReprocessOrganized: true);
		var results = CreateSut().Organize(options, null, CancellationToken.None).Actions;

		results.Single().Type.ShouldBe(FileActionType.Skipped);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void MovesMisfiledFileFromOtherToPhotos_GivenReprocess()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([]);
		_fileSystem.DirectoryExists(@"C:\src\Other").Returns(true);
		_fileSystem.EnumerateFiles(@"C:\src\Other", true).Returns([@"C:\src\Other\pic.jpg"]);
		SetupTakenAt(@"C:\src\Other\pic.jpg", MediaCategory.Photo, new DateTime(2019, 3, 2));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, ReprocessOrganized: true);
		var results = CreateSut().Organize(options, null, CancellationToken.None).Actions;

		results.Single().DestinationPath.ShouldBe(@"C:\src\Photos\2019\03\pic.jpg");
	}

	[Fact]
	public void DoesNotEnumerateOutputFolders_GivenReprocessNotRequested()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([]);
		_fileSystem.DirectoryExists(@"C:\src\Photos").Returns(true);

		CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		_fileSystem.DidNotReceive().EnumerateFiles(@"C:\src\Photos", true);
	}

	[Fact]
	public void StopsAfterBatchSize_GivenMoreFilesExist()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\b.jpg", @"C:\src\c.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));
		SetupTakenAt(@"C:\src\b.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, BatchSize: 2);
		var result = CreateSut().Organize(options, null, CancellationToken.None);

		result.BatchLimitReached.ShouldBeTrue();
		result.Actions.Count.ShouldBe(2);
		result.Actions.Select(a => a.SourcePath).ShouldBe([@"C:\src\a.jpg", @"C:\src\b.jpg"]);
		_fileSystem.DidNotReceive().MoveFile(@"C:\src\c.jpg", Arg.Any<string>());
		_reader.DidNotReceive().Read(@"C:\src\c.jpg", Arg.Any<MediaCategory>());
	}

	[Fact]
	public void ReportsNoBatchLimit_GivenFewerFilesThanBatchSize()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, BatchSize: 5);
		var result = CreateSut().Organize(options, null, CancellationToken.None);

		result.BatchLimitReached.ShouldBeFalse();
		result.Actions.Count.ShouldBe(1);
	}

	[Fact]
	public void ReportsNoBatchLimit_GivenFileCountExactlyMatchesBatchSize()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\b.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));
		SetupTakenAt(@"C:\src\b.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, BatchSize: 2);
		var result = CreateSut().Organize(options, null, CancellationToken.None);

		result.BatchLimitReached.ShouldBeFalse();
		result.Actions.Count.ShouldBe(2);
	}

	[Fact]
	public void ExcludesMatchingFiles_WithoutConsumingBatchSlots()
	{
		SetupFiles(false, @"C:\src\skip.tmp", @"C:\src\a.jpg", @"C:\src\b.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));
		SetupTakenAt(@"C:\src\b.jpg", MediaCategory.Photo, new DateTime(2021, 1, 1));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, BatchSize: 2, ExcludePatterns: ["*.tmp"]);
		var result = CreateSut().Organize(options, null, CancellationToken.None);

		result.ExcludedCount.ShouldBe(1);
		result.BatchLimitReached.ShouldBeFalse();
		result.Actions.Count.ShouldBe(2);
		_fileSystem.DidNotReceive().MoveFile(@"C:\src\skip.tmp", Arg.Any<string>());
	}

	[Fact]
	public void SizeReadFailureLeavesPairInPlaceAndContinues()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\a.xmp", @"C:\src\b.txt");
		_fileSystem.GetFileSize(Arg.Any<string>()).Returns(1000);
		_fileSystem.GetFileSize(@"C:\src\a.xmp").Throws(new IOException("locked"));
		var options = new OrganizeOptions(_source, false, false, MinFileSizeBytes: 100);

		var result = CreateSut().Organize(options, null, CancellationToken.None);

		result.Actions.Select(a => a.Type).ShouldBe([FileActionType.Failed, FileActionType.Failed, FileActionType.Moved]);
		_fileSystem.Received(1).MoveFile(Arg.Any<string>(), Arg.Any<string>());
	}

	[Fact]
	public void ExcludesSmallFiles_GivenMinFileSize()
	{
		SetupFiles(false, @"C:\src\tiny.jpg");
		_fileSystem.GetFileSize(@"C:\src\tiny.jpg").Returns(100);

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, MinFileSizeBytes: 1024);
		var result = CreateSut().Organize(options, null, CancellationToken.None);

		result.ExcludedCount.ShouldBe(1);
		result.Actions.ShouldBeEmpty();
	}

	[Fact]
	public void SidecarFollowsPhoto_GivenSameBaseName()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\a.xmp");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var result = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		result.Actions[1].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.xmp");
		result.Actions[1].Category.ShouldBe(MediaCategory.Unknown);
	}

	[Fact]
	public void LivePhotoVideoFollowsPhoto_GivenSameBaseName()
	{
		SetupFiles(false, @"C:\src\a.heic", @"C:\src\a.mov");
		SetupTakenAt(@"C:\src\a.heic", MediaCategory.Photo, new DateTime(2021, 5, 10));
		SetupTakenAt(@"C:\src\a.mov", MediaCategory.Video, new DateTime(2021, 5, 11));

		var result = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		result.Actions[0].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.heic");
		result.Actions[1].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.mov");
	}

	[Fact]
	public void RawFollowsJpegDate_GivenOnlyJpegHasMetadata()
	{
		SetupFiles(false, @"C:\src\a.cr2", @"C:\src\a.jpg");
		_reader.Read(@"C:\src\a.cr2", MediaCategory.Photo).Returns(MediaMetadata.Empty);
		_fileSystem.GetCreationTime(@"C:\src\a.cr2").Returns(new DateTime(2015, 1, 1));
		_fileSystem.GetLastWriteTime(@"C:\src\a.cr2").Returns(new DateTime(2015, 1, 1));
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var result = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		result.Actions[0].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.cr2");
		result.Actions[1].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.jpg");
	}

	[Fact]
	public void CompanionRenameFollowsPrimarySuffix_GivenPrimaryCollision()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\a.xmp");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));
		_fileSystem.FileExists(@"C:\src\Photos\2021\05\a.jpg").Returns(true);

		var result = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		result.Actions[0].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a-2.jpg");
		result.Actions[1].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a-2.xmp");
	}

	[Fact]
	public void NonSidecarUnknownStillGoesToOther_GivenSameBaseNameAsPhoto()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\a.txt");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var result = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		result.Actions[1].DestinationPath.ShouldBe(@"C:\src\Other\a.txt");
	}

	[Fact]
	public void DoesNotEnumerateDuplicatesOrStateFolders_GivenRecurse()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([]);
		_fileSystem.EnumerateDirectories(_source, false).Returns([@"C:\src\Duplicates", @"C:\src\.photoorganizer"]);

		CreateSut().Organize(new OrganizeOptions(_source, Recurse: true, DryRun: false), null, CancellationToken.None);

		_fileSystem.DidNotReceive().EnumerateFiles(@"C:\src\Duplicates", true);
		_fileSystem.DidNotReceive().EnumerateFiles(@"C:\src\.photoorganizer", true);
	}

	[Fact]
	public void Throws_GivenAlreadyCancelledToken()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();

		Should.Throw<OperationCanceledException>(() =>
			CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, cancellation.Token));
	}

	[Fact]
	public void KeepsCompanionsInPlace_GivenPrimaryFails()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\a.xmp");
		_reader.Read(@"C:\src\a.jpg", MediaCategory.Photo).Returns(MediaMetadata.Empty);
		_fileSystem.GetCreationTime(@"C:\src\a.jpg").Returns(_ => throw new IOException("unreadable"));

		var result = CreateSut().Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), null, CancellationToken.None);

		result.Actions[0].Type.ShouldBe(FileActionType.Failed);
		result.Actions[1].Type.ShouldBe(FileActionType.Failed);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void ProcessesAllFiles_GivenSingleThreadRequested()
	{
		SetupFiles(false, @"C:\src\a.jpg", @"C:\src\b.txt");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: false, MaxDegreeOfParallelism: 1);
		var results = CreateSut().Organize(options, null, CancellationToken.None).Actions;

		results.Count.ShouldBe(2);
		results.ShouldAllBe(r => r.Type == FileActionType.Moved);
	}
}
