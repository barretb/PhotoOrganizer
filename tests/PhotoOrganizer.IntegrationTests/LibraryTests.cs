using System.Buffers.Binary;
using System.Diagnostics;
using PhotoOrganizer.Core;
using Shouldly;
using Xunit;

namespace PhotoOrganizer.IntegrationTests;

public sealed class LibraryTests : IDisposable
{
	private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("PhotoOrganizer-");
	private string Root => Path.Combine(_temp.FullName, "library");
	private string State => Path.Combine(Root, OrganizeService.StateFolderName);

	private string Write(string relative, string text = "photo data")
	{
		var path = Path.Combine(Root, relative);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	private static async Task<string> Run(int expectedExit, params string[] args)
	{
		var start = new ProcessStartInfo("dotnet")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		start.ArgumentList.Add(typeof(Cli.Program).Assembly.Location);
		foreach (var arg in args)
		{
			start.ArgumentList.Add(arg);
		}

		using var process = Process.Start(start)!;
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
		var output = await stdout + await stderr;
		process.ExitCode.ShouldBe(expectedExit, output);
		return output;
	}

	[Fact]
	public async Task PreviewIgnoresLogAndRealRunRefusesAnExistingFile()
	{
		var original = Write("important.jpg");
		var log = Path.Combine(Root, "new.log");
		await Run(0, Root, "--dry-run", "--log", original);
		await Run(0, Root, "--dry-run", "--log", log);
		await Run(1, Root, "--log", original);
		File.ReadAllText(original).ShouldBe("photo data");
		Directory.GetFileSystemEntries(Root).ShouldBe([original]);
	}

	[Fact]
	public async Task OnlyTheActiveLogIsExcluded()
	{
		Write("sub/run.log", "old log");
		await Run(0, Root, "-r", "--log", Path.Combine(Root, "run.log"));
		File.ReadAllText(Path.Combine(Root, "Other", "run.log")).ShouldBe("old log");
		File.ReadAllText(Path.Combine(Root, "run.log")).ShouldContain("Summary");
	}

	[Fact]
	public async Task CannotStartWithoutAnUndoManifest()
	{
		var original = Write("a.txt");
		var blocked = Write(".photoorganizer", "existing file");
		await Run(1, Root);
		File.Exists(original).ShouldBeTrue();
		File.ReadAllText(blocked).ShouldBe("existing file");
		Directory.Exists(Path.Combine(Root, "Other")).ShouldBeFalse();
	}

	private static List<ManifestEntry> ReadOpenManifest(RunManifest manifest)
	{
		// Permit the existing writer so this also checks flushing before disposal.
		using var stream = File.Open(manifest.FilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using var reader = new StreamReader(stream);
		return Manifest.Parse(reader.ReadToEnd());
	}

	[Fact]
	public void RapidRunsHaveSeparateReadableManifests()
	{
		Directory.CreateDirectory(Root);
		for (var i = 0; i < 5; i++)
		{
			using var manifest = new RunManifest(Root);
			manifest.Prepare();
			var entry = new ManifestEntry("move", $"file-{i}", "destination");
			manifest.Record(entry);
			ReadOpenManifest(manifest).Single().ShouldBe(entry);
		}

		Directory.GetFiles(State).Length.ShouldBe(5);
	}

	[Fact]
	public void CooperativeCancellationLeavesCompletedMovesUndoable()
	{
		var originals = Enumerable.Range(0, 5).Select(i => Write($"{i}.txt")).ToArray();
		using var cancellation = new CancellationTokenSource();
		using var manifest = new RunManifest(Root);
		var fs = new PhysicalFileSystem();
		var service = new OrganizeService(fs, new MetadataReader(), manifest);
		var options = new OrganizeOptions(Root, false, false, MaxDegreeOfParallelism: 1);
		Should.Throw<OperationCanceledException>(() => service.Organize(options, update =>
		{
			if (update.Phase == ProgressPhase.MovingFiles)
			{
				cancellation.Cancel();
			}
		}, cancellation.Token));

		var entries = ReadOpenManifest(manifest);
		entries.Count.ShouldBe(1);
		new UndoService(fs).Undo(entries, false, null, CancellationToken.None).Single().Success.ShouldBeTrue();
		originals.All(File.Exists).ShouldBeTrue();
	}

	[Fact]
	public async Task ConflictDoesNotRestoreAnUnrelatedFileFromAnIntermediateLocation()
	{
		var a = Path.Combine(Root, "before.jpg");
		var b = Write("Photos/current.jpg", "unrelated");
		var c = Write("Photos/current-dupe.jpg", "original");
		var manifest = Write(".photoorganizer/run.csv", Manifest.Serialize([
			new("move", a, b), new("dupe", b, c),
		]));
		await Run(1, "undo", manifest, "--dry-run");
		await Run(1, "undo", manifest);
		File.Exists(a).ShouldBeFalse();
		File.ReadAllText(b).ShouldBe("unrelated");
		File.ReadAllText(c).ShouldBe("original");
	}

	[Fact]
	public async Task PreviewAndUndoReplayTheWholeMoveCleanupDuplicateChain()
	{
		var keeper = Write("Photos/2023/04/keeper.jpg");
		File.SetLastWriteTime(keeper, new DateTime(2010, 1, 1));
		var original = Write("sub/IMG_20230402.jpg");
		await Run(0, Root, "--recurse", "--remove-empty", "--find-dupes", "--dupe-folder");
		var manifest = Directory.GetFiles(State).Single();
		var entries = Manifest.Parse(File.ReadAllText(manifest));
		entries.Select(e => e.Action).ShouldBe(["move", "rmdir", "dupe"]);
		await Run(0, "undo", manifest, "--dry-run");
		File.Exists(entries[^1].Destination).ShouldBeTrue();
		await Run(0, "undo", manifest);
		File.Exists(original).ShouldBeTrue();
		File.Exists(keeper).ShouldBeTrue();
	}

	[Fact]
	public async Task PreviewCountsAReprocessedPhotoOnceAndKeepsReceivingAncestors()
	{
		var source = Write("Photos/old/IMG_20230401.jpg");
		Directory.CreateDirectory(Path.Combine(Root, "Photos/2023/04"));
		var output = await Run(0, Root, "--dry-run", "--find-dupes", "--reprocess", "--remove-empty");
		output.ShouldNotContain("-dupe.jpg");
		output.Split("would remove empty directory").Length.ShouldBe(2);
		File.Exists(source).ShouldBeTrue();
		Directory.Exists(State).ShouldBeFalse();
		await Run(0, Root, "--find-dupes", "--reprocess", "--remove-empty");
		Manifest.Parse(File.ReadAllText(Directory.GetFiles(State).Single()))
			.Select(e => e.Action).ShouldBe(["move", "rmdir"]);
	}

	[Fact]
	public async Task BatchKeepsThePairTogetherEvenWhenOnlyItsSidecarCollides()
	{
		var existing = Write("Photos/2023/04/IMG_20230401.xmp", "existing");
		Write("IMG_20230401.jpg");
		Write("IMG_20230401.xmp", "new");
		await Run(0, Root, "--batch-size", "1");
		File.ReadAllText(existing).ShouldBe("existing");
		var stem = Path.Combine(Root, "Photos/2023/04/IMG_20230401-2");
		File.ReadAllText(stem + ".xmp").ShouldBe("new");
		File.Exists(stem + ".jpg").ShouldBeTrue();
	}

	[Fact]
	public async Task BatchingReprocessesPastCorrectlyPlacedFiles()
	{
		Write("Photos/2023/04/IMG_20230401.jpg");
		Write("Photos/2023/04/IMG_20230501.jpg");
		Write("Photos/2023/04/IMG_20230601.jpg");
		await Run(0, Root, "--reprocess", "--batch-size", "1");
		await Run(0, Root, "--reprocess", "--batch-size", "1");
		foreach (var month in new[] { "04", "05", "06" })
		{
			File.Exists(Path.Combine(Root, $"Photos/2023/{month}/IMG_2023{month}01.jpg")).ShouldBeTrue();
		}
	}

	[Fact]
	public async Task DuplicateAndCleanupPassesRespectFiltersAndCompanions()
	{
		Write("Photos/a.jpg");
		Write("Photos/a.xmp");
		Write("Photos/b.jpg");
		Write("Photos/b.xmp");
		Write("Photos/c.heic");
		Write("Photos/c.mov");
		Write("Photos/standalone.jpg");
		Write("Photos/skip/excluded.jpg");
		Write("Photos/tiny1.jpg", "x");
		Write("Photos/tiny2.jpg", "x");
		var empty = Directory.CreateDirectory(Path.Combine(Root, "skip/empty"));
		await Run(0, Root, "--find-dupes", "--remove-empty", "--exclude", "skip", "--min-size", "2");
		Directory.Exists(empty.FullName).ShouldBeTrue();
		Directory.Exists(State).ShouldBeFalse();
	}

	[Fact]
	public async Task PartialMoveFailureReturnsNonzeroAndRecordsOnlySuccessfulMoves()
	{
		var locked = Write("locked.txt");
		Write("free.txt");
		using var stream = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);
		await Run(1, Root);
		var entries = Manifest.Parse(File.ReadAllText(Directory.GetFiles(State).Single()));
		Path.GetFileName(entries.Single().Source).ShouldBe("free.txt");
		File.Exists(locked).ShouldBeTrue();
	}

	[Fact]
	public async Task FourCopiesAndAnOlderSameSizeFileFlagOnlyThreeCopies()
	{
		var unrelated = Write("Photos/unrelated.jpg", "unrelated!");
		File.SetLastWriteTime(unrelated, new DateTime(2000, 1, 1));
		for (var i = 0; i < 4; i++)
		{
			var copy = Write($"Photos/copy{i}.jpg", "photo data");
			File.SetLastWriteTime(copy, new DateTime(2020, 1, i + 1));
		}

		await Run(0, Root, "--find-dupes");
		var entries = Manifest.Parse(File.ReadAllText(Directory.GetFiles(State).Single()));
		entries.Count.ShouldBe(3);
		File.Exists(unrelated).ShouldBeTrue();
		File.Exists(Path.Combine(Root, "Photos/copy0.jpg")).ShouldBeTrue();
		entries.ShouldAllBe(e => e.Action == Manifest.DupeAction && File.ReadAllText(e.Destination!) == "photo data");
	}

	[Theory]
	[InlineData("Photos")]
	[InlineData("Photos/2023")]
	[InlineData(".photoorganizer")]
	public async Task RefusesJunctionsInDestinationAndStateDirectories(string relative)
	{
		var original = Write("IMG_20230401.jpg");
		var outside = await CreateJunction(relative);
		await Run(1, Root);
		Directory.GetFileSystemEntries(outside).ShouldBeEmpty();
		File.Exists(original).ShouldBeTrue();
	}

	[Theory]
	[InlineData("--find-dupes")]
	[InlineData("--reprocess")]
	public async Task DirectScansRefuseLinkedOutputRoots(string option)
	{
		var outside = await CreateJunction("Photos");
		File.WriteAllText(Path.Combine(outside, "one.jpg"), "same");
		File.WriteAllText(Path.Combine(outside, "two.jpg"), "same");
		await Run(1, Root, option);
		Directory.GetFiles(outside).Select(Path.GetFileName).Order().ShouldBe(["one.jpg", "two.jpg"]);
	}

	[Fact]
	public async Task DuplicateDestinationFailurePreservesTheEarlierMove()
	{
		var original = Write("IMG_20230401.jpg");
		var keeper = Write("Photos/2023/04/keeper.jpg");
		File.SetLastWriteTime(keeper, new DateTime(2010, 1, 1));
		var outside = await CreateJunction("Duplicates/Photos");
		await Run(1, Root, "--find-dupes", "--dupe-folder");
		Directory.GetFileSystemEntries(outside).ShouldBeEmpty();
		var manifest = Directory.GetFiles(State).Single();
		Manifest.Parse(File.ReadAllText(manifest)).Single().Source.ShouldBe(original);
		await Run(0, "undo", manifest);
		File.Exists(original).ShouldBeTrue();
	}

	[Fact]
	public async Task FolderContainingOnlyAJunctionIsNotEmpty()
	{
		await CreateJunction("parent/link");
		var preview = await Run(0, Root, "--remove-empty", "--dry-run");
		preview.ShouldNotContain("would remove empty directory");
		await Run(0, Root, "--remove-empty");
		Directory.Exists(State).ShouldBeFalse();
	}

	[Fact]
	public async Task UndoRefusesToRestoreThroughAJunction()
	{
		var moved = Write("Photos/organized.jpg");
		var outside = await CreateJunction("incoming");
		var manifest = Write(".photoorganizer/run.csv", Manifest.Serialize([
			new("move", Path.Combine(Root, "incoming", "original.jpg"), moved),
		]));
		await Run(1, "undo", manifest, "--dry-run");
		await Run(1, "undo", manifest);
		Directory.GetFileSystemEntries(outside).ShouldBeEmpty();
		File.Exists(moved).ShouldBeTrue();
	}

	[Fact]
	public async Task SeparateAlbumsCannotCreateFalseCompanions()
	{
		var existing = Write("Photos/2023/06/IMG_20230611.cr2", "other camera");
		Write("A/IMG_20230611.jpg");
		Write("A/IMG_20230611.xmp");
		Write("B/IMG_20230611.png");

		await Run(0, Root, "-r");
		var folder = Path.GetDirectoryName(existing)!;
		var photo = Directory.GetFiles(folder, "*.jpg").Single();
		var png = Directory.GetFiles(folder, "*.png").Single();
		File.Exists(Path.ChangeExtension(photo, ".xmp")).ShouldBeTrue();
		new[] { existing, photo, png }.Select(Path.GetFileNameWithoutExtension).Distinct().Count().ShouldBe(3);
	}

	[Fact]
	public async Task PreviewAndUndoAllowADuplicateToReuseACleanedDirectoryName()
	{
		File.SetLastWriteTime(Write("Photos/keeper.jpg"), new DateTime(2000, 1, 1));
		var original = Write("Photos/copy.jpg");
		var reused = Directory.CreateDirectory(Path.Combine(Root, "Photos/copy-dupe.jpg")).FullName;
		var output = await Run(0, Root, "--remove-empty", "--find-dupes", "--dry-run");
		output.ReplaceLineEndings("").ShouldNotContain("copy-dupe-2.jpg");
		await Run(0, Root, "--remove-empty", "--find-dupes");
		File.Exists(reused).ShouldBeTrue();
		var manifest = Directory.GetFiles(State).Single();
		await Run(0, "undo", manifest, "--dry-run");
		await Run(0, "undo", manifest);
		Directory.Exists(reused).ShouldBeTrue();
		File.Exists(original).ShouldBeTrue();
	}

	[Fact]
	public async Task DuplicateRenameAvoidsUnrelatedSidecar()
	{
		File.SetLastWriteTime(Write("Photos/keeper.jpg"), new DateTime(2000, 1, 1));
		Write("Photos/copy.jpg");
		Write("Photos/copy-dupe.xmp");
		var preview = await Run(0, Root, "--find-dupes", "--dry-run");
		preview.ReplaceLineEndings("").ShouldContain("copy-dupe-2.jpg");
		await Run(0, Root, "--find-dupes");
		File.Exists(Path.Combine(Root, "Photos/copy-dupe-2.jpg")).ShouldBeTrue();
	}

	[Fact]
	public async Task LockedSidecarLeavesPairTogetherAndIndependentMovesUndoable()
	{
		var photo = Write("IMG_20230510.jpg");
		var sidecar = Write("IMG_20230510.xmp");
		var other = Write("notes.txt");
		using var locked = File.Open(sidecar, FileMode.Open, FileAccess.Read, FileShare.None);
		await Run(1, Root, "--threads", "1");
		File.Exists(photo).ShouldBeTrue();
		File.Exists(sidecar).ShouldBeTrue();
		File.Exists(other).ShouldBeFalse();
		var manifest = Directory.GetFiles(State).Single();
		await Run(0, "undo", manifest);
		File.Exists(other).ShouldBeTrue();
		File.Exists(photo).ShouldBeTrue();
	}

	[Fact]
	public void CooperativeCancelCannotSplitACompanionGroup()
	{
		Write("IMG_20230510.jpg");
		Write("IMG_20230510.xmp");
		Write("z.txt");
		using var cancellation = new CancellationTokenSource();
		using var manifest = new RunManifest(Root);
		var service = new OrganizeService(new PhysicalFileSystem(), new MetadataReader(), manifest);
		Should.Throw<OperationCanceledException>(() => service.Organize(new OrganizeOptions(Root, false, false, 1), update =>
		{
			if (update.Phase == ProgressPhase.MovingFiles && update.CurrentPath!.Contains("IMG_"))
			{
				cancellation.Cancel();
			}
		}, cancellation.Token));

		ReadOpenManifest(manifest).Count(e => e.Source.Contains("IMG_")).ShouldBe(2);
	}

	[Theory]
	[InlineData(0, "2023/05")]
	[InlineData(3551234500L, "2016/07")]
	public async Task MovieDateFallsBackToFilenameOnlyWhenCreationTimeIsUnset(long timestamp, string expectedMonth)
	{
		// Minimal ISO media container with a version-zero movie header.
		var header = new byte[100];
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)timestamp);
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 1000);
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), 5000);
		var path = Write("VID_20230510.mp4");
		File.WriteAllBytes(path, [
			0, 0, 0, 28, .. "ftypisom"u8, 0, 0, 0, 1, .. "isomiso2mp41"u8,
			0, 0, 0, 116, .. "moov"u8, 0, 0, 0, 108, .. "mvhd"u8, .. header,
		]);

		await Run(0, Root);
		File.Exists(Path.Combine(Root, "Videos", expectedMonth, Path.GetFileName(path))).ShouldBeTrue();
	}

	[Theory]
	[InlineData("garbage")]
	[InlineData("\"move\",\"C:\\test.jpg\"")]
	[InlineData("\"rmdir\",\"C:\\test\",\"\",\"extra\"")]
	[InlineData("\"unknown\",\"C:\\test\",\"\"")]
	public async Task MalformedManifestFailsBeforeMovingAnything(string invalid)
	{
		var moved = Write("Photos/new.jpg");
		var original = Path.Combine(Root, "old.jpg");
		var valid = Manifest.Serialize([new("move", original, moved)]);
		var manifest = Write("bad.csv", valid.Insert(valid.IndexOf('\n') + 1, invalid.Replace(@"C:\test", Path.Combine(Root, "test")) + "\n"));
		await Run(1, "undo", manifest);
		File.Exists(moved).ShouldBeTrue();
		File.Exists(original).ShouldBeFalse();
	}

	[Fact]
	public async Task InvalidOptionsDoNotStartOrganizing()
	{
		var original = Write("file.txt");
		await Run(1, Root, "--batch-size", "0");
		await Run(1, Root, "--dupe-folder");
		File.Exists(original).ShouldBeTrue();
	}

	private string? _junction;

	private async Task<string> CreateJunction(string relative)
	{
		var outside = Directory.CreateDirectory(Path.Combine(_temp.FullName, "outside")).FullName;
		var link = Path.GetFullPath(Path.Combine(Root, relative));
		Directory.CreateDirectory(Path.GetDirectoryName(link)!);
		var start = new ProcessStartInfo("cmd.exe")
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			ArgumentList = { "/d", "/c", "mklink", "/J", link, outside },
		};
		using var process = Process.Start(start)!;
		await process.WaitForExitAsync();
		process.ExitCode.ShouldBe(0);
		_junction = link;
		return outside;
	}

	public void Dispose()
	{
		if (_junction is not null)
		{
			Directory.Delete(_junction);
		}

		_temp.Delete(recursive: true);
	}
}
