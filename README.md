# PhotoOrganizer

A .NET 10 console application that organizes photo and video files into a dated
folder structure, with optional duplicate flagging and empty-folder cleanup.
Built with [Spectre.Console](https://spectreconsole.net/) and
[MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet).

## Usage

```
photoorganizer <sourcePath> [-r|--recurse] [--find-dupes] [--dupe-folder] [--dry-run]
               [--remove-empty] [--reprocess] [--batch-size N] [--threads N]
               [--exclude PATTERN]... [--min-size BYTES] [--log PATH]

photoorganizer undo <manifestPath> [--dry-run]
```

See [docs/user-guide.md](docs/user-guide.md) for the full user manual.

## What it does

- **Organize pass** — moves every file in the source folder into:
  - `Photos\yyyy\MM\` (by EXIF date, then a date parsed from the file name, then file date)
  - `Videos\yyyy\MM\` (by QuickTime/MP4/AVI creation date, with the same fallbacks)
  - `Other\` (flat) for everything that is neither
  - Name collisions get `-2`, `-3`, … suffixes. Nothing is ever overwritten or deleted.
  - Companion files travel together: RAW+JPEG pairs, Live Photo HEIC+MOV pairs, and
    sidecars (`.xmp`, `.aae`, `.thm`, `.lrv`) follow their primary file — including
    its collision suffix. The member with the most reliable date leads.
  - `--exclude` globs and `--min-size` drop unwanted files before they are counted.
- **Duplicate pass** (`--find-dupes`) — prefilters by size, then by metadata signature
  (dimensions / duration), then confirms candidates byte-identical with tiered
  xxHash128 hashing (first 64 KB, then full content). Confirmed duplicates are renamed
  with a `-dupe` suffix, or moved to a `Duplicates\` folder with `--dupe-folder`.
- **Cleanup** (`--remove-empty`) — removes directories left empty by the moves,
  using a non-recursive delete that cannot remove a folder containing files.
- **Manifest + undo** — every mutating run writes a CSV manifest to
  `<source>\.photoorganizer\`; `photoorganizer undo <manifest>` replays it backwards,
  restoring files and recreated folders without ever overwriting anything.
- **Logging** — `--log <path>` mirrors all progress output, the summary, and failures
  to a file.

## Performance

- Metadata reads (the dominant cost) run in parallel; collision naming stays
  sequential and deterministic, then the moves run in parallel again. Control the
  worker count with `--threads` (default: processor count).
- The duplicate pass groups by file size first and reads metadata only for files
  whose category and size collide with another file's.
- The organize pass never descends into the `Photos\`/`Videos\`/`Other\` output
  trees, so re-runs over an already-organized library are near-instant.

## Progress and cancellation

Core passes stream `ProgressUpdate` records (phase, processed/total, current
path, optional slow-file warning) to a callback; the CLI's `ProgressLogger`
renders them as timestamped phase start/finish lines, throttled progress lines,
and immediate warnings. Ctrl+C cancels cooperatively; a second Ctrl+C force-kills.

## Project structure

```
src/PhotoOrganizer.Cli    Spectre.Console.Cli entry point and rendering
src/PhotoOrganizer.Core   All logic behind IFileSystem / IMetadataReader abstractions
tests/PhotoOrganizer.Core.Tests   xUnit + Shouldly + NSubstitute unit tests
```

Key types in Core: `MediaClassifier` (extension → category), `DateResolver`
(metadata date, else earliest file date), `UniqueNameGenerator` (collision and
`-dupe` suffixing), `OrganizeService` (pass 1), `DuplicateFinder` (pass 2),
`EmptyDirectoryCleaner`, and the real adapters `PhysicalFileSystem` /
`MetadataReader`.

## Building and testing

```bash
dotnet build
dotnet test
dotnet run --project src/PhotoOrganizer.Cli -- <sourcePath> --recurse --dry-run
```

Package versions are managed centrally in `Directory.Packages.props`.
Warnings are treated as errors. Design notes live in
[docs/superpowers/specs](docs/superpowers/specs/2026-07-23-photo-organizer-design.md).

## Security and safety notes

- Junction and symlink **directories are never followed** during enumeration, so a
  link inside the source cannot pull outside files into the run. Reparse-point
  *files* (OneDrive/Dropbox placeholders) are still processed. Inaccessible
  folders are skipped rather than aborting the run.
- Every console/log output path is markup-escaped; error output carries exception
  messages only, never stack traces.
- `undo` refuses manifest entries with relative paths, never overwrites, and never
  deletes. Manifests are plain CSV data files — don't open them in Excel and
  re-save, and treat a hand-edited manifest as untrusted.
- The app runs with the invoking user's privileges, makes no network calls, and
  its only deletion API is the non-recursive empty-directory delete.

## License

Licensed under the [Apache License 2.0](LICENSE).
