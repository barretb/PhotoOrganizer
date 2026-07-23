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
  headers for videos). If a file has no date metadata, the **earlier of its file
  dates** (created / modified) is used instead.
- If two files would end up with the same name in the same folder, the later one
  is renamed `name-2.jpg`, `name-3.jpg`, and so on. No file is ever overwritten.
- Files already inside `Photos\`, `Videos\`, or `Other\` are skipped, so it is
  safe to run the tool again after adding new files.

## Options

| Option | What it does |
|---|---|
| `-r`, `--recurse` | Also organize files found in subfolders of the source. |
| `--dry-run` | Show every planned move/rename without touching anything. |
| `--remove-empty` | After organizing, delete folders left empty by the moves. Only truly empty folders can be removed. Skipped during a dry run. |
| `--find-dupes` | Run a second pass that flags likely duplicates (see below). |

## Finding duplicates

```
photoorganizer C:\Users\me\Pictures --find-dupes
```

The duplicate pass compares files inside the organized `Photos\` and `Videos\`
folders:

- **Photos** are considered likely duplicates when they have the same file size
  and the same pixel dimensions.
- **Videos** are considered likely duplicates when they have the same file size,
  duration, and dimensions.

In each group of likely duplicates, the **oldest file keeps its name**; the
others are renamed with a `-dupe` suffix, e.g. `IMG_1234-dupe.jpg`. Nothing is
deleted — you review the `-dupe` files yourself and decide what to keep. Files
already flagged are left alone on later runs.

> Note: this comparison is a strong hint, not proof. Two different files can
> coincidentally share a signature, so review before deleting anything.

## Stopping a run

Press `Ctrl+C` to cancel. Files already moved stay where they are; running the
tool again picks up where it left off.
