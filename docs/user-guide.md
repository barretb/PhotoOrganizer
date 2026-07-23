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

After a run, your source folder contains three new top-level folders:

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
  of its file dates** (created / modified) used.
- **Files that belong together stay together.** A RAW+JPEG pair, a Live Photo's
  HEIC+MOV pair, and sidecar files (`.xmp`, `.aae`, `.thm`, `.lrv`) sharing a
  photo's name all move to the same folder, keeping any rename suffix in sync.
- If two files would end up with the same name in the same folder, the later one
  is renamed `name-2.jpg`, `name-3.jpg`, and so on. No file is ever overwritten.
- Files already inside `Photos\`, `Videos\`, or `Other\` are skipped, so it is
  safe to run the tool again after adding new files.

## Options

| Option | What it does |
|---|---|
| `-r`, `--recurse` | Also organize files found in subfolders of the source. |
| `--dry-run` | Show every planned action without touching anything. Fully simulates the other options too: duplicates are detected as if the planned moves had happened, and folders that would become empty are listed. |
| `--remove-empty` | After organizing, delete folders left empty by the moves. Only truly empty folders can be removed. In a dry run, prints the folders that would be removed. |
| `--find-dupes` | Run a second pass that flags likely duplicates (see below). |
| `--dupe-folder` | With `--find-dupes`: instead of renaming duplicates in place, move them into a `Duplicates\` folder that mirrors their original subpath — easy to review and bulk-delete. |
| `--exclude PATTERN` | Skip files or folders matching a glob pattern (e.g. `--exclude "*.tmp" --exclude "@eaDir"`). Repeatable; matches folder names too, case-insensitively. |
| `--min-size BYTES` | Skip files smaller than this size — e.g. `--min-size 10240` ignores thumbnails under 10 KB. |
| `--log PATH` | Also write everything the run prints (progress, summary, failures) to a file you can review later. |
| `--reprocess` | Re-evaluate files already inside `Photos\`, `Videos\`, and `Other\` (ignored by default). Files whose correct folder has changed — a fixed date, or a photo that landed in `Other\` — are moved to the right place; files already in the right place are left untouched. The organized folders are always scanned fully, even without `--recurse`. |
| `--batch-size N` | Organize at most N files in this run, then stop. If more files remain, a yellow notice is printed at exit: run the same command again to continue where it left off. Useful for working through a huge library in controlled chunks. Applies to the organize pass; `--find-dupes` and `--remove-empty` still run afterwards. |
| `--threads N` | How many files to process at once. Defaults to your processor count, which is right for SSDs. On an older spinning hard drive, try `--threads 1` or `2` if a run seems slow. |

## Finding duplicates

```
photoorganizer C:\Users\me\Pictures --find-dupes
```

The duplicate pass compares files inside the organized `Photos\` and `Videos\`
folders in three stages: same file size first, then same metadata signature
(pixel dimensions for photos; duration and dimensions for videos), and finally a
**content hash check that proves the files are byte-for-byte identical** —
different files are never flagged, no matter how similar they look.

In each group of confirmed duplicates, the **oldest file keeps its place**; the
others are renamed with a `-dupe` suffix (e.g. `IMG_1234-dupe.jpg`), or — with
`--dupe-folder` — moved into `Duplicates\`, mirroring where they came from.
Nothing is deleted; you review the flagged files and decide what to keep. Files
already flagged are left alone on later runs.

## Undoing a run

Every run that changes anything writes a **manifest** to the
`<source>\.photoorganizer\` folder and prints its path. To reverse that run:

```
photoorganizer undo "C:\path\to\.photoorganizer\manifest-20260723-142927.csv"
```

Files move back to where they came from and removed folders are recreated. The
undo never overwrites: if a file's original spot is occupied or the file has
moved since, that entry is skipped and reported. `--dry-run` previews an undo.

Combined with `--dry-run`, the duplicate pass previews accurately: files that the
organize pass *would* move into `Photos\` or `Videos\` are included in the
comparison at their planned locations, alongside files already organized.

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

- **Folder shortcuts are not followed.** Junctions and symbolic links inside the
  source are ignored, so the tool can never wander outside the folder you gave it.
  Cloud placeholder files (OneDrive, Dropbox) are still organized normally.
- **Folders it can't read are skipped**, not fatal — the run continues and the
  summary reports any per-file failures.
- Deleted empty folders do **not** go to the Recycle Bin, but only truly empty
  folders can ever be removed, and `undo` recreates them.

## Stopping a run

Press `Ctrl+C` once to cancel gracefully — files already moved stay where they
are, and running the tool again picks up where it left off. If the run is stuck
inside a slow network operation, press `Ctrl+C` a second time to force quit.
