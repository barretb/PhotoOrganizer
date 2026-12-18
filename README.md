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
  - Name collisions get `-2`, `-3`, … suffixes. Existing files are never overwritten.
  - Companion files travel together: RAW+JPEG pairs, Live Photo HEIC+MOV pairs, and
    sidecars (`.xmp`, `.aae`, `.thm`, `.lrv`) follow their primary file — including
    its collision suffix. The member with the most reliable date leads.
    An unrelated photo or sidecar with the same base name also triggers a suffix.
    If a move fails, the app tries to return any companions it already moved.
  - `--batch-size` keeps companion groups together. The first group can exceed the
    target. Already settled files take no slots when using `--reprocess`.
- **Cleanup** (`--remove-empty`) removes empty directories after organizing
  and before duplicate detection. It respects excluded folders.
- **Duplicate detection** (`--find-dupes`) checks standalone media using size,
  metadata, xxHash128 (first 64 KB, then full content) and a final byte comparison.
  Companion groups and sidecars stay untouched. Copies get a `-dupe` suffix or
  move to `Duplicates\` with `--dupe-folder`.
- **Filters** apply to both organizing and duplicate detection. Use `--exclude`
  to skip matching names and `--min-size` to skip smaller files.
- **Manifest and undo** record completed moves and directory removals in a unique
  CSV under `<source>\.photoorganizer\`. Use `photoorganizer undo <manifest>`
  to replay the changes in reverse, including after cooperative cancellation.
- **Logging** requires a new path for `--log <path>`. Dry runs ignore `--log`
  and write neither a log nor a manifest.

## Performance

- Metadata reads (the dominant cost) run in parallel; collision naming stays
  sequential and deterministic, then the moves run in parallel again. Control the
  worker count with `--threads` (default: processor count).
- The duplicate pass groups by file size first and reads metadata only for files
  whose category and size collide with another file's.
- The organize pass skips the `Photos\`, `Videos\` and `Other\` output trees
  unless you request `--reprocess`.

## Progress and cancellation

Core passes stream `ProgressUpdate` records (phase, processed/total, current
path, optional slow-file warning) to a callback; the CLI's `ProgressLogger`
renders them as timestamped phase start/finish lines, throttled progress lines,
and immediate warnings. Ctrl+C lets active groups finish. A second Ctrl+C forces
the process to exit and can interrupt recording a move. The CLI returns 0 on
success, 1 for run failures or incomplete undo, and 2 on cooperative cancellation.

## Project structure

```
src/PhotoOrganizer.Cli    Spectre.Console.Cli entry point and rendering
src/PhotoOrganizer.Core   All logic behind IFileSystem / IMetadataReader abstractions
tests/PhotoOrganizer.Core.Tests   xUnit + Shouldly + NSubstitute unit tests
tests/PhotoOrganizer.IntegrationTests   Windows CLI and temporary-library tests
```

Key types in Core: `MediaClassifier` (extension → category), `DateResolver`
(metadata, filename, then earliest file date), `UniqueNameGenerator` (collision and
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

- Scans skip directory junctions and symlinks. The app rejects linked directory
  components in explicit scan roots, move destinations, state and undo paths.
  Reparse-point files such as cloud placeholders are still processed.
- Every console/log output path is markup-escaped; error output carries exception
  messages only, never stack traces.
- `undo` refuses manifest entries with relative paths, never overwrites, and never
  deletes. Manifests are plain CSV data files — don't open them in Excel and
  re-save, and treat a hand-edited manifest as untrusted.
- The app runs with the invoking user's privileges, makes no network calls, and
  its only deletion API is the non-recursive empty-directory delete.

## License

Licensed under the [Apache License 2.0](LICENSE).
