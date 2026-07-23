# PhotoOrganizer Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Console app that moves photos/videos into `Photos\yyyy\MM` / `Videos\yyyy\MM` folders by metadata date (file date fallback), with collision-safe renaming and an optional duplicate-flagging second pass.

**Architecture:** Three projects — `PhotoOrganizer.Core` (all logic behind `IFileSystem`/`IMetadataReader` abstractions), `PhotoOrganizer.Cli` (Spectre.Console.Cli command + progress UI), `PhotoOrganizer.Core.Tests` (xUnit). Core never touches Spectre; CLI never contains logic.

**Tech Stack:** .NET 10, Spectre.Console + Spectre.Console.Cli, MetadataExtractor, xUnit + Shouldly + NSubstitute, Central Package Management.

## Global Constraints

- `TreatWarningsAsErrors=true`, `Nullable=enable`, `ImplicitUsings=enable`, `LangVersion=latest`, `NoWarn=1591`
- Tabs for indentation, Allman braces, file-scoped namespaces, one type per file
- Package versions only in `Directory.Packages.props`
- **Never delete, never overwrite**: all destination paths made unique before moving; `File.Move` without overwrite
- `--dry-run` performs zero filesystem mutations
- Async/long-running methods take `CancellationToken` as final parameter
- Photo extensions: jpg jpeg png gif bmp tiff tif heic heif webp cr2 nef arw dng orf rw2
- Video extensions: mp4 mov avi mkv wmv m4v mpg mpeg 3gp webm mts m2ts

---

### Task 1: Solution scaffold

**Files:** Create `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `.gitignore`, `PhotoOrganizer.slnx`, `src/PhotoOrganizer.Core/PhotoOrganizer.Core.csproj`, `src/PhotoOrganizer.Cli/PhotoOrganizer.Cli.csproj` (references Core; packages Spectre.Console, Spectre.Console.Cli), `tests/PhotoOrganizer.Core.Tests/PhotoOrganizer.Core.Tests.csproj` (references Core; xunit, Shouldly, NSubstitute, MS Test SDK).

- [ ] Create all files; `dotnet build` passes; commit.

### Task 2: MediaClassifier

**Files:** `src/PhotoOrganizer.Core/MediaCategory.cs`, `MediaClassifier.cs`; test `tests/.../MediaClassifier_Classify_Tests.cs`

**Produces:** `enum MediaCategory { Photo, Video, Unknown }`; `static MediaCategory MediaClassifier.Classify(string path)` — case-insensitive extension match.

- [ ] Failing tests (`.JPG`→Photo, `.mov`→Video, `.txt`/no-extension→Unknown, each listed extension), minimal impl (two `FrozenSet<string>`), pass, commit.

### Task 3: Abstractions + DateResolver

**Files:** `src/PhotoOrganizer.Core/MediaMetadata.cs`, `IMetadataReader.cs`, `IFileSystem.cs`, `DateResolver.cs`; test `DateResolver_Resolve_Tests.cs`

**Produces:**
```csharp
public sealed record MediaMetadata(DateTime? TakenAt, int? Width, int? Height, TimeSpan? Duration);
public interface IMetadataReader { MediaMetadata Read(string path, MediaCategory category); }
public interface IFileSystem
{
	IEnumerable<string> EnumerateFiles(string root, bool recurse);
	bool FileExists(string path);
	bool DirectoryExists(string path);
	void CreateDirectory(string path);
	void MoveFile(string sourcePath, string destinationPath); // must throw if destination exists
	DateTime GetCreationTime(string path);
	DateTime GetLastWriteTime(string path);
	long GetFileSize(string path);
}
public sealed class DateResolver(IMetadataReader metadataReader, IFileSystem fileSystem)
{ public DateTime Resolve(string path, MediaCategory category); }
```
Resolution: `TakenAt` if present, else `min(creation, lastWrite)`. Metadata reader exceptions fall through to file dates.

- [ ] Failing tests (metadata wins; fallback picks earlier of the two file dates; reader throwing → fallback), impl, pass, commit.

### Task 4: UniqueNameGenerator

**Files:** `src/PhotoOrganizer.Core/UniqueNameGenerator.cs`; test `UniqueNameGenerator_Tests.cs`

**Produces:** `static string UniqueNameGenerator.MakeUnique(string desiredPath, Func<string, bool> exists, string suffixSeparator = "-")` — returns `desiredPath` if free; else `name-2.ext`, `name-3.ext`, …; and `static string AppendSuffix(string path, string suffix)` → `name-dupe.ext` (dupe pass composes: `-dupe`, then MakeUnique over `name-dupe` yielding `-dupe-2`).

- [ ] Failing tests (free path unchanged; `-2` then `-3`; extension preserved; dupe suffix composition), impl, pass, commit.

### Task 5: OrganizeService

**Files:** `src/PhotoOrganizer.Core/OrganizeOptions.cs`, `FileActionType.cs`, `FileAction.cs`, `OrganizeService.cs`; test `OrganizeService_Organize_Tests.cs`

**Produces:**
```csharp
public sealed record OrganizeOptions(string SourcePath, bool Recurse, bool DryRun);
public enum FileActionType { Moved, MovedRenamed, Skipped, Failed }
public sealed record FileAction(string SourcePath, string? DestinationPath, FileActionType Type, MediaCategory Category, string? Error = null);
public sealed class OrganizeService(IFileSystem fs, IMetadataReader reader)
{ public IReadOnlyList<FileAction> Organize(OrganizeOptions options, Action<string>? onFile, CancellationToken cancellationToken); }
```
Rules: skip Unknown category and anything already under `<source>\Photos` / `<source>\Videos`; dest = `<source>\{Photos|Videos}\yyyy\MM\name`; unique-name before move; per-file try/catch → `Failed`; dry-run computes actions (uniqueness vs. both disk and previously planned paths) without calling `CreateDirectory`/`MoveFile`.

- [ ] Failing tests with NSubstitute `IFileSystem`/`IMetadataReader` (photo moved to dated path; video likewise; unknown skipped; output-tree files skipped; collision gets `-2`; two same-named sources in one dry run get distinct planned names; dry-run never calls MoveFile/CreateDirectory; reader failure still moves via file-date fallback; locked file → Failed and run continues), impl, pass, commit.

### Task 6: DuplicateFinder

**Files:** `src/PhotoOrganizer.Core/DuplicateFinder.cs`; test `DuplicateFinder_Tests.cs`

**Produces:**
```csharp
public sealed class DuplicateFinder(IFileSystem fs, IMetadataReader reader)
{ public IReadOnlyList<FileAction> FlagDuplicates(string organizedRoot, bool dryRun, Action<string>? onFile, CancellationToken cancellationToken); }
```
Signature: photos `(size, width, height)`, videos `(size, duration, width, height)`; metadata unreadable → `(size)` bucket kept separate from signature buckets. Groups of 2+: earliest `min(creation,lastWrite)` keeps name; others renamed via `AppendSuffix("-dupe")` + `MakeUnique`. Names already ending in `-dupe`/`-dupe-N` are excluded from flagging. Returns `MovedRenamed` actions (dry-run: computed only).

- [ ] Failing tests (identical signatures → all but oldest renamed `-dupe`; different dimensions same size → not grouped; unreadable metadata not grouped with readable; already-`-dupe` file untouched; rename collision → `-dupe-2`; dry-run no mutations), impl, pass, commit.

### Task 6b: EmptyDirectoryCleaner (added 2026-07-23 mid-build)

**Files:** `src/PhotoOrganizer.Core/EmptyDirectoryCleaner.cs`; test `EmptyDirectoryCleaner_Tests.cs`. Also: `IFileSystem` gains `IEnumerable<string> EnumerateDirectories(string root, bool recurse)` and `void DeleteDirectory(string path)` (non-recursive — throws if not empty); `OrganizeOptions` gains `RemoveEmptyDirectories`; Unknown files route to flat `<source>\Other\` in `OrganizeService` (skip files already under it).

**Produces:** `public sealed class EmptyDirectoryCleaner(IFileSystem fs) { public IReadOnlyList<string> RemoveEmptyDirectories(string root, CancellationToken cancellationToken); }` — deepest-first; a dir is removable when it has no files and no surviving subdirectories; root itself never removed; per-dir failures skipped.

- [ ] Failing tests (empty leaf removed; dir with file kept; parent removed after only child removed; root kept; delete failure skipped, run continues), impl, pass, commit.

### Task 7: Real adapters

**Files:** `src/PhotoOrganizer.Core/PhysicalFileSystem.cs`, `MetadataReader.cs` (add MetadataExtractor package refs)

`PhysicalFileSystem.MoveFile` uses `File.Move(src, dest)` (no-overwrite overload). `MetadataReader`: photos — ExifSubIfd `DateTimeOriginal` else Exif `DateTime`, dimensions from Jpeg/Png/Exif directories; videos — QuickTime/MP4 movie header created date + duration + track dimensions; any exception → metadata with nulls (callers treat as fallback). No unit tests (thin wrappers over framework/library); verified by the smoke test in Task 9.

- [ ] Implement, build clean, commit.

### Task 8: CLI

**Files:** `src/PhotoOrganizer.Cli/Program.cs`, `OrganizeCommand.cs`

`CommandApp<OrganizeCommand>`; settings: `[CommandArgument(0, "<sourcePath>")]`, `--recurse|-r`, `--find-dupes`, `--dry-run`. Validate source exists. Spectre `Status`/`Progress` while running; results rendered as summary `Table` (moved per category, renamed, dupes flagged, skipped, failed) plus a red list of failures and, in dry-run, the planned-action list. Exit code 0 (or 1 if source invalid).

- [ ] Implement, build, commit.

### Task 9: Smoke test, docs, finish

- [ ] Create a temp folder with fabricated photo/video/other files (some with EXIF dates via test asset or file-date-only), run `dotnet run -- <tmp> --recurse --dry-run`, then real run, then `--find-dupes`; verify structure, no data loss (file count identical before/after), collision and dupe naming.
- [ ] Write `README.md` (developer) and `docs/user-guide.md` (user manual).
- [ ] `dotnet format`, `dotnet build`, `dotnet test` all clean; commit; merge feature branch to main; delete branch.
