# PhotoOrganizer User Guide

PhotoOrganizer tidies a folder full of photos and videos into a clean, dated
folder structure. It never deletes or overwrites your files — it only moves and
renames them.

## Quick start

Preview what would happen (nothing is changed):

```
photoorganizer C:\Users\me\Pictures --recurse --dry-run
```

Then run it for real:

```
photoorganizer C:\Users\me\Pictures --recurse
```

## What you get

PhotoOrganizer creates these folders as needed.

```
Pictures\
├── Photos\2023\07\IMG_1234.jpg     ← photos, by year and month taken
├── Videos\2021\12\holiday.mp4      ← videos, by year and month recorded
└── Other\somefile.pdf              ← everything else, no date subfolders
```

- The date comes from the file's **embedded metadata** (EXIF for photos, movie
  headers for videos). If a file has no date metadata, a **date in the file name**
  is used next (`IMG_20210510_123456.jpg`, WhatsApp's `IMG-20200101-WA0001.jpg`,
  `Screenshot 2023-04-11…`, and similar). Only as a last resort is the **earlier
  of its file dates** (created / modified) used. A zero QuickTime creation
  timestamp falls back to the filename and file dates.
- **Files that belong together stay together.** A RAW+JPEG pair, a Live Photo's
  HEIC+MOV pair, and sidecar files (`.xmp`, `.aae`, `.thm`, `.lrv`) sharing a
  photo's name in the same source folder share a destination and suffix.
  If only `IMG.xmp` collides, the pair becomes `IMG-2.jpg` and `IMG-2.xmp`.
  A matching base name from another folder also gets a suffix to avoid
  creating unrelated pairs. Filters apply to each file before grouping.
  If a group member fails to move, PhotoOrganizer tries to return the others
  to their original locations. It reports any file it cannot return and
  keeps that move in the undo manifest.
- If two files would end up with the same name in the same folder, the later one
  is renamed `name-2.jpg`, `name-3.jpg`, and so on. No file is ever overwritten.
- Files already inside `Photos\`, `Videos\`, or `Other\` are skipped, so it is
  safe to run the tool again after adding new files.

## Options

| Option | What it does |
|---|---|
| `-r`, `--recurse` | Also organize files found in subfolders of the source. |
| `--dry-run` | Preview moves, cleanup and duplicates without writing a log, manifest or files. Later passes use the planned locations. A preview cannot predict permission errors or files changing during a run. |
| `--remove-empty` | After organizing, delete folders left empty by the moves. Only truly empty folders can be removed. In a dry run, prints the folders that would be removed. |
| `--find-dupes` | Run a second pass that flags likely duplicates (see below). |
| `--dupe-folder` | Requires `--find-dupes`. Move duplicates into a `Duplicates\` folder that mirrors their original subpath — easy to review and bulk-delete. |
| `--exclude PATTERN` | Skip files or folders matching a glob pattern (e.g. `--exclude "*.tmp" --exclude "@eaDir"`). Repeatable; matches folder names too, case-insensitively. |
| `--min-size BYTES` | Skip smaller files. An unreadable size leaves the group in place and counts as a failure. For example, `--min-size 10240` ignores thumbnails under 10 KB. |
| `--log PATH` | Write progress, summary and failures to a new file. An existing path stops the run before organizing starts. Choose a fresh name for each batch. Dry runs ignore this option. |
| `--reprocess` | Re-evaluate files already inside `Photos\`, `Videos\`, and `Other\` (ignored by default). Files whose correct folder has changed — a fixed date, or a photo that landed in `Other\` — are moved to the right place; files already in the right place are left untouched. The organized folders are always scanned fully, even without `--recurse`. |
| `--batch-size N` | Target N files during organizing. A group that won't fit waits for the next batch, unless it is the first group. A photo and sidecar move together even with `--batch-size 1`. Files already in place use no slots during `--reprocess`. Repeat the command when the CLI reports more files. Cleanup and duplicate detection still run across the library. |
| `--threads N` | How many files to process at once. Defaults to your processor count, which is right for SSDs. On an older spinning hard drive, try `--threads 1` or `2` if a run seems slow. |

## Finding duplicates

```
photoorganizer C:\Users\me\Pictures --find-dupes
```

The duplicate pass checks standalone media in `Photos\` and `Videos\`. It
honors `--exclude` and `--min-size`. Sidecars and media with same-stem
companions in the same folder stay in place, even if the companion is excluded.
This protects pairs at the cost of leaving some duplicates for manual review.

The app narrows candidates by media category, size, available dimensions and
video duration. It hashes the first 64 KB, then the full file, and compares
matching files byte for byte before flagging them.

In each group of confirmed duplicates, the **oldest file keeps its place**; the
others are renamed with a `-dupe` suffix (e.g. `IMG_1234-dupe.jpg`), or — with
`--dupe-folder` — moved into `Duplicates\`, mirroring where they came from.
Nothing is deleted; you review the flagged files and decide what to keep. Files
already flagged are left alone on later runs.

## Undoing a run

Before the first move or directory removal, the app opens a unique CSV manifest
in `<source>\.photoorganizer\`. If it cannot open the file, it stops. Each
successful action gets a row immediately. To reverse a run, use the path printed
by the app. Preview the undo by adding `--dry-run`.

```
photoorganizer undo "C:\path\to\.photoorganizer\manifest-20260723-142927-1b85928b89a94fd79164840cef733409.csv"
```

Undo checks the CSV header, record structure and absolute paths before moving
anything. It works backward through the recorded changes and recreates removed
directories. A `rollback` row cancels a move the app already reversed.
If an original path is occupied or a moved file is missing, undo skips that
action and earlier moves that depend on it. Independent actions continue.
Only use manifests you trust. Undo checks paths and cannot tell whether someone
replaced a file at its final location.

## Reading the progress log

Every run prints a timestamped log line when a phase starts and finishes, with a
count and duration, e.g.:

```
[13:59:05] Scanning for files…
[13:59:07]   12,400 — IMG_4410.jpg
[13:59:12] Scanning for files finished — 182,563 item(s) in 6.8s
[13:59:12] Reading file metadata…
```

During long phases a progress line appears every couple of seconds showing how
far along the run is and which file is being processed — so if a run looks
stuck, the log tells you exactly which phase and file it is on. Files that take
unusually long to read (more than a few seconds, common on network drives)
produce a yellow warning naming the file.

On very large libraries, expect `Planning destinations` and `Collecting file
sizes` to take a while on network drives — they check the destination folder
for every file. The log now makes that visible instead of silent.

## Good to know

- Scans skip junctions and symbolic links to directories. The app refuses linked
  directories in paths it needs to enter directly, including output and undo
  paths. Cloud placeholder files are still eligible.
- **Folders it can't read are skipped**, not fatal — the run continues and the
  summary reports any per-file failures.
- Deleted empty folders do **not** go to the Recycle Bin, but only truly empty
  folders can ever be removed, and `undo` recreates them.

## Stopping a run

Press `Ctrl+C` once to cancel after active companion groups finish. Completed
changes stay in place and can be reversed using the manifest. A second `Ctrl+C` forces the process to
exit, which can interrupt a move before the app records it.

The CLI returns `0` on success, `1` for a failed run, partial failure or skipped
undo actions, and `2` on cooperative cancellation.
