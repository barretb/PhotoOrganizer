using Shouldly;

namespace PhotoOrganizer.Core.Tests;

public class FilenameDateParser_TryParse_Tests
{
	[Theory]
	[InlineData("IMG_20210510_123456", 2021, 5, 10, 12, 34, 56)]
	[InlineData("PXL_20220305_091500123", 2022, 3, 5, 9, 15, 0)]
	[InlineData("VID_20191231_235959", 2019, 12, 31, 23, 59, 59)]
	public void ParsesDateAndTime_GivenCompactTimestampNames(string name, int y, int mo, int d, int h, int mi, int s)
	{
		FilenameDateParser.TryParse(name).ShouldBe(new DateTime(y, mo, d, h, mi, s));
	}

	[Theory]
	[InlineData("IMG-20200101-WA0001", 2020, 1, 1)]
	[InlineData("Screenshot 2023-04-11 at 10.15.30", 2023, 4, 11)]
	[InlineData("Screenshot_2023-04-11-10-15-30", 2023, 4, 11)]
	[InlineData("photo.2018_07_22.edited", 2018, 7, 22)]
	[InlineData("20210510", 2021, 5, 10)]
	public void ParsesDate_GivenVariousConventions(string name, int y, int mo, int d)
	{
		FilenameDateParser.TryParse(name)!.Value.Date.ShouldBe(new DateTime(y, mo, d));
	}

	[Theory]
	[InlineData("IMG_20\u0661\u06620101")]
	[InlineData("IMG_1234")]
	[InlineData("holiday photo")]
	[InlineData("12345678")]
	[InlineData("IMG_20211399")]
	[InlineData("20230230_120000")]
	[InlineData("999920200101")]
	[InlineData("")]
	public void ReturnsNull_GivenNoValidDate(string name)
	{
		FilenameDateParser.TryParse(name).ShouldBeNull();
	}

	[Fact]
	public void IgnoresInvalidTime_GivenValidDate()
	{
		FilenameDateParser.TryParse("IMG_20210510_996677")!.Value.ShouldBe(new DateTime(2021, 5, 10));
	}
}
