using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class OrganizeService_Organize_Tests
{
	private const string Source = @"C:\src";

	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
	private readonly IMetadataReader _reader = Substitute.For<IMetadataReader>();

	private OrganizeService CreateSut()
	{
		return new OrganizeService(_fileSystem, _reader);
	}

	private void SetupFiles(bool recurse, params string[] files)
	{
		_fileSystem.EnumerateFiles(Source, recurse).Returns(files);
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

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: false, DryRun: false), null, CancellationToken.None);

		results.Single().ShouldBe(new FileAction(@"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg", FileActionType.Moved, MediaCategory.Photo));
		_fileSystem.Received().CreateDirectory(@"C:\src\Photos\2021\05");
		_fileSystem.Received().MoveFile(@"C:\src\a.jpg", @"C:\src\Photos\2021\05\a.jpg");
	}

	[Fact]
	public void MovesVideoToDatedFolder_GivenMetadataDate()
	{
		SetupFiles(false, @"C:\src\clip.mp4");
		SetupTakenAt(@"C:\src\clip.mp4", MediaCategory.Video, new DateTime(2019, 12, 31));

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: false, DryRun: false), null, CancellationToken.None);

		results.Single().DestinationPath.ShouldBe(@"C:\src\Videos\2019\12\clip.mp4");
		_fileSystem.Received().MoveFile(@"C:\src\clip.mp4", @"C:\src\Videos\2019\12\clip.mp4");
	}

	[Fact]
	public void MovesUnknownFileToFlatOtherFolder()
	{
		SetupFiles(false, @"C:\src\notes.txt");

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: false, DryRun: false), null, CancellationToken.None);

		results.Single().ShouldBe(new FileAction(@"C:\src\notes.txt", @"C:\src\Other\notes.txt", FileActionType.Moved, MediaCategory.Unknown));
		_fileSystem.Received().MoveFile(@"C:\src\notes.txt", @"C:\src\Other\notes.txt");
		_reader.DidNotReceiveWithAnyArgs().Read(default!, default);
	}

	[Fact]
	public void SkipsFiles_GivenAlreadyInOutputFolders()
	{
		SetupFiles(true,
			@"C:\src\Photos\2020\01\x.jpg",
			@"C:\src\Videos\2020\01\y.mp4",
			@"C:\src\Other\z.txt");

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: true, DryRun: false), null, CancellationToken.None);

		results.ShouldAllBe(r => r.Type == FileActionType.Skipped);
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
	}

	[Fact]
	public void RenamesWithNumericSuffix_GivenDestinationExists()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));
		_fileSystem.FileExists(@"C:\src\Photos\2021\05\a.jpg").Returns(true);

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: false, DryRun: false), null, CancellationToken.None);

		results.Single().Type.ShouldBe(FileActionType.MovedRenamed);
		_fileSystem.Received().MoveFile(@"C:\src\a.jpg", @"C:\src\Photos\2021\05\a-2.jpg");
	}

	[Fact]
	public void PlansDistinctNames_GivenTwoSourcesWithSameName_InDryRun()
	{
		SetupFiles(true, @"C:\src\a.jpg", @"C:\src\sub\a.jpg");
		SetupTakenAt(@"C:\src\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 10));
		SetupTakenAt(@"C:\src\sub\a.jpg", MediaCategory.Photo, new DateTime(2021, 5, 11));

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: true, DryRun: true), null, CancellationToken.None);

		results[0].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a.jpg");
		results[1].DestinationPath.ShouldBe(@"C:\src\Photos\2021\05\a-2.jpg");
		_fileSystem.DidNotReceiveWithAnyArgs().MoveFile(default!, default!);
		_fileSystem.DidNotReceiveWithAnyArgs().CreateDirectory(default!);
	}

	[Fact]
	public void FallsBackToFileDate_GivenReaderThrows()
	{
		SetupFiles(false, @"C:\src\a.jpg");
		_reader.Read(@"C:\src\a.jpg", MediaCategory.Photo).Throws(new IOException("corrupt"));
		_fileSystem.GetCreationTime(@"C:\src\a.jpg").Returns(new DateTime(2015, 3, 1));
		_fileSystem.GetLastWriteTime(@"C:\src\a.jpg").Returns(new DateTime(2016, 4, 1));

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: false, DryRun: false), null, CancellationToken.None);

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

		var results = CreateSut().Organize(new OrganizeOptions(Source, Recurse: false, DryRun: false), null, CancellationToken.None);

		results[0].Type.ShouldBe(FileActionType.Failed);
		results[0].Error.ShouldNotBeNull();
		results[1].Type.ShouldBe(FileActionType.Moved);
	}
}
