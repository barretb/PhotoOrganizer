using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class MediaClassifier_Classify_Tests
{
	[Theory]
	[InlineData("a.jpg")]
	[InlineData("a.jpeg")]
	[InlineData("a.png")]
	[InlineData("a.gif")]
	[InlineData("a.bmp")]
	[InlineData("a.tiff")]
	[InlineData("a.tif")]
	[InlineData("a.heic")]
	[InlineData("a.heif")]
	[InlineData("a.webp")]
	[InlineData("a.cr2")]
	[InlineData("a.nef")]
	[InlineData("a.arw")]
	[InlineData("a.dng")]
	[InlineData("a.orf")]
	[InlineData("a.rw2")]
	public void ReturnsPhoto_GivenPhotoExtension(string path)
	{
		MediaClassifier.Classify(path).ShouldBe(MediaCategory.Photo);
	}

	[Theory]
	[InlineData("a.mp4")]
	[InlineData("a.mov")]
	[InlineData("a.avi")]
	[InlineData("a.mkv")]
	[InlineData("a.wmv")]
	[InlineData("a.m4v")]
	[InlineData("a.mpg")]
	[InlineData("a.mpeg")]
	[InlineData("a.3gp")]
	[InlineData("a.webm")]
	[InlineData("a.mts")]
	[InlineData("a.m2ts")]
	public void ReturnsVideo_GivenVideoExtension(string path)
	{
		MediaClassifier.Classify(path).ShouldBe(MediaCategory.Video);
	}

	[Theory]
	[InlineData(@"C:\pics\HOLIDAY.JPG", MediaCategory.Photo)]
	[InlineData(@"C:\vids\Clip.MOV", MediaCategory.Video)]
	public void IgnoresCase_GivenUppercaseExtension(string path, MediaCategory expected)
	{
		MediaClassifier.Classify(path).ShouldBe(expected);
	}

	[Theory]
	[InlineData("a.txt")]
	[InlineData("a.pdf")]
	[InlineData("archive.zip")]
	[InlineData("noextension")]
	[InlineData("")]
	public void ReturnsUnknown_GivenNonMediaPath(string path)
	{
		MediaClassifier.Classify(path).ShouldBe(MediaCategory.Unknown);
	}
}
