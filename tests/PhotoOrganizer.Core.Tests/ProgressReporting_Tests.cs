using NSubstitute;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class ProgressReporting_Tests
{
	private const string _source = @"C:\src";

	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
	private readonly IMetadataReader _reader = Substitute.For<IMetadataReader>();
	private readonly List<ProgressUpdate> _updates = [];
	private readonly Lock _gate = new();

	private void Collect(ProgressUpdate update)
	{
		lock (_gate)
		{
			_updates.Add(update);
		}
	}

	[Fact]
	public void OrganizeReportsAllPhases_GivenFilesToMove()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([@"C:\src\a.jpg", @"C:\src\b.jpg"]);
		_reader.Read(Arg.Any<string>(), MediaCategory.Photo).Returns(new MediaMetadata(new DateTime(2021, 5, 10), null, null, null));

		new OrganizeService(_fileSystem, _reader)
			.Organize(new OrganizeOptions(_source, Recurse: false, DryRun: false), Collect, CancellationToken.None);

		_updates.Count(u => u.Phase == ProgressPhase.Enumerating).ShouldBe(2);
		_updates.Count(u => u.Phase == ProgressPhase.ReadingMetadata).ShouldBe(2);
		_updates.Where(u => u.Phase == ProgressPhase.ReadingMetadata).ShouldAllBe(u => u.Total == 2);
		_updates.Count(u => u.Phase == ProgressPhase.PlanningDestinations).ShouldBe(2);
		_updates.Count(u => u.Phase == ProgressPhase.MovingFiles).ShouldBe(2);
	}

	[Fact]
	public void OrganizeSkipsMovePhase_GivenDryRun()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([@"C:\src\a.jpg"]);
		_reader.Read(@"C:\src\a.jpg", MediaCategory.Photo).Returns(new MediaMetadata(new DateTime(2021, 5, 10), null, null, null));

		new OrganizeService(_fileSystem, _reader)
			.Organize(new OrganizeOptions(_source, Recurse: false, DryRun: true), Collect, CancellationToken.None);

		_updates.ShouldNotContain(u => u.Phase == ProgressPhase.MovingFiles);
	}

	[Fact]
	public void OrganizeReportsSlowFileWarning_GivenZeroThreshold()
	{
		_fileSystem.EnumerateFiles(_source, false).Returns([@"C:\src\a.jpg"]);
		_reader.Read(@"C:\src\a.jpg", MediaCategory.Photo).Returns(new MediaMetadata(new DateTime(2021, 5, 10), null, null, null));

		var options = new OrganizeOptions(_source, Recurse: false, DryRun: true, SlowFileThreshold: TimeSpan.Zero);
		new OrganizeService(_fileSystem, _reader).Organize(options, Collect, CancellationToken.None);

		_updates.ShouldContain(u => u.Warning != null && u.Warning.Contains(@"C:\src\a.jpg"));
	}

	[Fact]
	public void DuplicateFinderReportsSizeCollectionButNoMetadataPhase_GivenUniqueSizes()
	{
		_fileSystem.DirectoryExists(@"C:\src\Photos").Returns(true);
		_fileSystem.EnumerateFiles(@"C:\src\Photos", true).Returns([@"C:\src\Photos\a.jpg", @"C:\src\Photos\b.jpg"]);
		_fileSystem.GetFileSize(@"C:\src\Photos\a.jpg").Returns(1000);
		_fileSystem.GetFileSize(@"C:\src\Photos\b.jpg").Returns(2000);

		new DuplicateFinder(_fileSystem, _reader)
			.FlagDuplicates(_source, dryRun: false, [], null, null, Collect, CancellationToken.None);

		_updates.Count(u => u.Phase == ProgressPhase.CollectingFileSizes).ShouldBe(2);
		_updates.ShouldNotContain(u => u.Phase == ProgressPhase.ReadingMetadata);
	}

	[Fact]
	public void CleanerReportsDirectoryProgress()
	{
		_fileSystem.EnumerateDirectories(_source, true).Returns([@"C:\src\empty"]);
		_fileSystem.EnumerateFiles(@"C:\src\empty", false).Returns([]);
		_fileSystem.EnumerateDirectories(@"C:\src\empty", false).Returns([]);

		new EmptyDirectoryCleaner(_fileSystem).RemoveEmptyDirectories(_source, Collect, CancellationToken.None);

		_updates.Single(u => u.Phase == ProgressPhase.ScanningDirectories).Total.ShouldBe(1);
	}
}
