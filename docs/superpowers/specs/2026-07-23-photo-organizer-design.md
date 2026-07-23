# PhotoOrganizer — Design Spec (2026-07-23)

## Purpose

A .NET 10 console application (Spectre.Console) that organizes photo and video files
from a source folder into a `Photos\yyyy\MM\` / `Videos\yyyy\MM\` structure, with an
optional second pass that flags likely duplicate files.

## CLI

```
photoorganizer <source-path> [--recurse] [--find-dupes] [--dry-run] [--remove-empty]
```

| Argument / option | Meaning |
|---|---|
| `<source-path>` | Required. Folder to scan. |
| `--recurse` / `-r` | Also scan subdirectories of the source. |
| `--find-dupes` | After organizing, run a second pass over the organized tree flagging likely duplicates. |
| `--dry-run` | Print every planned move/rename; touch nothing. |
| `--remove-empty` | After organizing, remove directories under the source that are left empty. |
| `--batch-size N` | Pass 1 stops enumerating after N candidate files; seeing one file beyond the limit proves more remain and triggers an exit notice. Later passes still run. |
| `--reprocess` | Re-evaluate files already inside the output folders (ignored by default); files whose computed destination differs from their current path are moved, files already in place are skipped (checked before unique-naming, so a file is never collision-renamed against itself). Output trees are scanned recursively regardless of `--recurse`. |

## Pass 1 — Organize

1. Enumerate files in the source (recursively when `--recurse`). Files already under
   `<source>\Photos\` or `<source>\Videos\` are skipped.
2. Classify by extension:
   - **Photos**: jpg, jpeg, png, gif, bmp, tiff, tif, heic, heif, webp, cr2, nef, arw, dng, orf, rw2
   - **Videos**: mp4, mov, avi, mkv, wmv, m4v, mpg, mpeg, 3gp, webm, mts, m2ts
   - Anything else is **Other** and is moved to a flat `<source>\Other\` folder
     (no year/month subfolders). Files already under `<source>\Other\` are skipped.
3. Resolve the file's date, in reliability order (`DateSource`):
   - Metadata first, via the MetadataExtractor package — EXIF `DateTimeOriginal`
     (falling back to EXIF `DateTime`) for photos; QuickTime/MP4 creation date for videos.
   - Then a date parsed from the file name (`FilenameDateParser`: yyyyMMdd or
     yyyy-MM-dd forms with optional time, validated).
   - Fallback: the **earlier** of the file's creation time and last-write time.
3b. Companion groups (same source directory + base name; members are media files
   and sidecars .xmp/.aae/.thm/.lrv, requiring ≥2 members and ≥1 media file) are
   planned together: the primary (best DateSource, photos beating videos on ties)
   is planned normally and companions land in its folder with its final base name.
3c. `--exclude` glob patterns (matched against names and folder segments) and
   `--min-size` drop files during enumeration, before batch counting.
4. Move to `<source>\{Photos|Videos}\yyyy\MM\<filename>`.
   - `MM` is zero-padded numeric (`2023\07`).
   - If the destination name exists, append `-2`, `-3`, … before the extension until unique.

## Empty-directory cleanup (`--remove-empty`)

After pass 1, every directory under the source — excluding the source root
itself — that contains no files and no subdirectories is removed, deepest-first
so emptied parents are also removed. Deletion uses the **non-recursive**
directory delete API, which throws if the directory is not empty: a folder
containing any file can never be removed. Failures are reported and skipped.

In a dry run nothing is deleted; instead the sweep predicts which directories
would be empty once the planned moves had happened and lists them.

## Pass 2 — Duplicate flagging (`--find-dupes`)

1. Scan all files under `<source>\Photos\` and `<source>\Videos\`.
2. Group by content signature:
   - Photos: file size + pixel dimensions (from metadata).
   - Videos: file size + duration + dimensions (from metadata).
   - Files whose signature can't be read fall back to file size only and are never
     grouped with signature-bearing files.
In a dry run the scan additionally treats pass 1's planned photo/video moves as
if they already sat at their planned destinations (reading size/metadata/dates
from the still-in-place source files), so the preview matches what a real
combined run would flag.

2b. Signature matches are confirmed byte-identical by tiered xxHash128 hashing:
   first 64 KB, then full content. Unhashable files are never grouped. With
   `--dupe-folder`, confirmed duplicates move to `<source>\Duplicates\<mirrored
   subpath>` instead of being renamed.

3. In each group of 2+ files, the file with the earliest resolved date keeps its name;
   every other member is renamed with `-dupe` before the extension
   (`-dupe-2`, `-dupe-3`, … if that name is taken). Files already carrying a `-dupe`
   suffix are not re-flagged.

## Manifest and undo

Every mutating run writes a CSV manifest (`action,source,destination`; actions
move/dupe/rmdir, chronological order) to `<source>\.photoorganizer\`. The `undo`
command replays a manifest in reverse via `UndoService`: files move back
(skipped, never overwritten, when the original spot is occupied or the file is
gone) and removed directories are recreated. The state folder, the `Duplicates`
folder, and the active `--log` file are excluded from organizing.

## Safety guarantees (hard requirements)

- The application **never deletes** a file. (`--remove-empty` removes only
  directories proven empty via a non-recursive delete that throws otherwise.)
- The application **never overwrites** a file: every move/rename first computes a
  destination name that does not exist; moves use non-overwriting APIs so a race
  still cannot clobber a file.
- `--dry-run` performs zero filesystem mutations.
- Failures on individual files (locked, permission denied, unreadable metadata,
  unreadable size) are reported and skipped; the run continues. Inaccessible
  directories are skipped during enumeration.
- Reparse-point directories (junctions/symlinks) are never yielded or entered, so
  enumeration cannot escape the source tree; reparse-point files (cloud
  placeholders) are still processed.
- Undo rejects manifest entries with relative paths.
- All user-controlled strings in console output are markup-escaped; errors expose
  exception messages only. Accepted risk: manifest CSVs are data files — a
  filename starting with '=' could render as a formula if opened in Excel.

## Performance (added 2026-07-23)

- Pass 1 runs in three phases: parallel classify/metadata-read, sequential
  collision-free destination planning (deterministic, enumeration order), then
  parallel move execution. `--threads` bounds the parallelism (default:
  processor count).
- Enumeration never descends into the `Photos`/`Videos`/`Other` output trees;
  a safety-net check still skips any output-tree file that reaches planning.
- The duplicate pass groups by (category, file size) first and reads metadata
  only within groups of 2+; size-unique files are never opened.

## Architecture

```
src/PhotoOrganizer.Cli    — Spectre.Console.Cli command, progress UI, summary table
src/PhotoOrganizer.Core   — all logic (no Spectre dependency)
tests/PhotoOrganizer.Core.Tests — xUnit + Shouldly + NSubstitute
```

Core components:

- `MediaClassifier` — extension → Photo | Video | Unknown.
- `IMetadataReader` / `MetadataReader` — wraps MetadataExtractor; returns
  `MediaMetadata` (taken date?, width?, height?, duration?).
- `IFileSystem` / `PhysicalFileSystem` — thin abstraction (enumerate, exists,
  move-no-overwrite, timestamps) so logic is unit-testable.
- `DateResolver` — metadata date, else min(created, modified).
- `DestinationPlanner` — computes target path + unique-name suffixing.
- `OrganizeService` — pass 1 orchestration; returns per-file results.
- `DuplicateFinder` — pass 2 signature grouping + rename planning.

CLI renders progress (Spectre `Progress`) and a final summary table: moved per
category, collision renames, dupes flagged, skipped/untouched, errors.

## Testing

Unit tests (no real disk except temp-dir integration tests where cheap) for:
classification, date resolution + fallback ordering, unique-name suffixing,
organize orchestration (moves, skips, errors), dupe grouping and keep-oldest
selection, dry-run performing no mutations.

## Out of scope

Copy mode, separate output root, month-name folders, hash-based (content) duplicate
detection, undo. All noted as possible future work.
