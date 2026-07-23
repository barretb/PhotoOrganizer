using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class DateResolver_Resolve_Tests
{
	private const string Path = @"C:\src\photo.jpg";

	private readonly IMetadataReader _reader = Substitute.For<IMetadataReader>();
	private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();

	private DateResolver CreateSut()
	{
		return new DateResolver(_reader, _fileSystem);
	}

	[Fact]
	public void ReturnsMetadataDate_GivenTakenAtPresent()
	{
		var taken = new DateTime(2019, 5, 4, 10, 30, 0);
		_reader.Read(Path, MediaCategory.Photo).Returns(new MediaMetadata(taken, null, null, null));
		_fileSystem.GetCreationTime(Path).Returns(new DateTime(2024, 1, 1));
		_fileSystem.GetLastWriteTime(Path).Returns(new DateTime(2024, 1, 2));

		CreateSut().Resolve(Path, MediaCategory.Photo).ShouldBe(taken);
	}

	[Fact]
	public void ReturnsCreationTime_GivenNoMetadataDateAndCreationEarlier()
	{
		_reader.Read(Path, MediaCategory.Photo).Returns(new MediaMetadata(null, null, null, null));
		_fileSystem.GetCreationTime(Path).Returns(new DateTime(2020, 3, 1));
		_fileSystem.GetLastWriteTime(Path).Returns(new DateTime(2021, 6, 1));

		CreateSut().Resolve(Path, MediaCategory.Photo).ShouldBe(new DateTime(2020, 3, 1));
	}

	[Fact]
	public void ReturnsLastWriteTime_GivenNoMetadataDateAndLastWriteEarlier()
	{
		_reader.Read(Path, MediaCategory.Photo).Returns(new MediaMetadata(null, null, null, null));
		_fileSystem.GetCreationTime(Path).Returns(new DateTime(2023, 9, 9));
		_fileSystem.GetLastWriteTime(Path).Returns(new DateTime(2018, 2, 2));

		CreateSut().Resolve(Path, MediaCategory.Photo).ShouldBe(new DateTime(2018, 2, 2));
	}

	[Fact]
	public void PrefersFilenameDate_OverFileDates_GivenNoMetadataDate()
	{
		var path = @"C:\src\IMG_20190815_101112.jpg";
		_reader.Read(path, MediaCategory.Photo).Returns(MediaMetadata.Empty);
		_fileSystem.GetCreationTime(path).Returns(new DateTime(2024, 1, 1));
		_fileSystem.GetLastWriteTime(path).Returns(new DateTime(2024, 1, 1));

		CreateSut().Resolve(path, MediaCategory.Photo).ShouldBe(new DateTime(2019, 8, 15, 10, 11, 12));
	}

	[Fact]
	public void PrefersMetadataDate_OverFilenameDate()
	{
		var path = @"C:\src\IMG_20190815_101112.jpg";
		var taken = new DateTime(2018, 2, 3);
		_reader.Read(path, MediaCategory.Photo).Returns(new MediaMetadata(taken, null, null, null));

		CreateSut().Resolve(path, MediaCategory.Photo).ShouldBe(taken);
	}

	[Fact]
	public void FallsBackToFileDates_GivenReaderThrows()
	{
		_reader.Read(Path, MediaCategory.Photo).Throws(new IOException("corrupt"));
		_fileSystem.GetCreationTime(Path).Returns(new DateTime(2017, 7, 7));
		_fileSystem.GetLastWriteTime(Path).Returns(new DateTime(2017, 8, 8));

		CreateSut().Resolve(Path, MediaCategory.Photo).ShouldBe(new DateTime(2017, 7, 7));
	}
}
