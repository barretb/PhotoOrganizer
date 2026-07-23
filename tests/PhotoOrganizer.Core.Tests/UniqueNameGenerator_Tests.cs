using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class UniqueNameGenerator_Tests
{
	[Fact]
	public void MakeUnique_ReturnsOriginal_GivenPathFree()
	{
		var result = UniqueNameGenerator.MakeUnique(@"C:\out\photo.jpg", _ => false);

		result.ShouldBe(@"C:\out\photo.jpg");
	}

	[Fact]
	public void MakeUnique_AppendsTwo_GivenPathTaken()
	{
		var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\out\photo.jpg" };

		var result = UniqueNameGenerator.MakeUnique(@"C:\out\photo.jpg", taken.Contains);

		result.ShouldBe(@"C:\out\photo-2.jpg");
	}

	[Fact]
	public void MakeUnique_AppendsThree_GivenTwoTaken()
	{
		var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			@"C:\out\photo.jpg",
			@"C:\out\photo-2.jpg",
		};

		var result = UniqueNameGenerator.MakeUnique(@"C:\out\photo.jpg", taken.Contains);

		result.ShouldBe(@"C:\out\photo-3.jpg");
	}

	[Fact]
	public void MakeUnique_HandlesFileWithoutExtension()
	{
		var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\out\photo" };

		var result = UniqueNameGenerator.MakeUnique(@"C:\out\photo", taken.Contains);

		result.ShouldBe(@"C:\out\photo-2");
	}

	[Fact]
	public void AppendSuffix_InsertsSuffixBeforeExtension()
	{
		var result = UniqueNameGenerator.AppendSuffix(@"C:\out\clip.mp4", "-dupe");

		result.ShouldBe(@"C:\out\clip-dupe.mp4");
	}

	[Fact]
	public void MakeUnique_ComposesWithDupeSuffix_GivenDupeNameTaken()
	{
		var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\out\clip-dupe.mp4" };
		var desired = UniqueNameGenerator.AppendSuffix(@"C:\out\clip.mp4", "-dupe");

		var result = UniqueNameGenerator.MakeUnique(desired, taken.Contains);

		result.ShouldBe(@"C:\out\clip-dupe-2.mp4");
	}
}
