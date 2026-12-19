# Rip Sort

Rip Sort is a portable Windows app that organizes DVD rips you already have. It copies selected MKVs into a movie folder with named extras and selectable versions for Jellyfin. Rip Sort is an independent project.

## Download and run

Download `RipSort.exe` from this repository's Releases page and run it on Windows. The app uses Windows Forms on .NET 10 and includes the runtime, so nothing else needs installing. Install VLC in its standard Windows location if you want clip previews.

**On a Mac (preview):** download `RipSort-mac-apple-silicon.zip` (M1 and later) or `RipSort-mac-intel.zip`, unzip it and move `RipSort.app` to Applications. The app is not notarized by Apple, so the first time you open it macOS says it cannot check it for malicious software. Choose **Done**, then open **System Settings → Privacy & Security**, scroll to the message about Rip Sort and choose **Open Anyway**. On older macOS versions, right-click the app and choose **Open** instead. You only need to do this once. For clip previews, install VLC in Applications. The default destination on a Mac is `~/Movies`.

1. Open a folder containing MKVs. Use **Add disc folder** to add the rest of a set in disc order.
2. Enter the movie folder name and mark each cut as **Main feature**. For multiple cuts, enter a unique label for each in **Extra name / version label**.
3. Name and categorize the extras. **Match pasted extras** accepts a text listing with runtimes and works offline. Use **Auto-categorize** to assign categories from recognizable names.
4. Select **Review and export** to check paths, file sizes, and conflicts. The default destination is `C:\video`. Use **Change destination** to choose a different folder. Rip Sort copies the selected files and keeps the originals.

## Quick tour

A one-disc rip, from opening the folder to a Jellyfin-ready movie folder. The films, studio and disc database are made up.

![Opening a one-disc rip, matching a pasted extras listing, previewing a clip in VLC and exporting](docs/tutorial/one-disc.gif)

A two-disc set with a theatrical and an extended cut:

![Adding a second disc, matching both discs from one listing and exporting two versions](docs/tutorial/two-discs.gif)

## Example listing

Paste the extras section for the specific edition you ripped. Here is a fictional example:

```text
DISC ONE
Theatrical Trailer (1:42)
Making of the Film (8:15)
DISC TWO
Cast Interview (12:20)
```

You can also paste a whole DVDCompare page (Ctrl+A, Ctrl+C). Rip Sort splits it into releases and preselects the one whose runtimes best fit your clips. Releases often share disc content, so a listing from another country can name your disc's extras when your own edition lists no runtimes.

Rip Sort matches by disc and runtime. Review near matches and possible compilations before applying them. Runtime matching and percentage previews use the duration stored in each MKV file. You can always name and categorize files manually.

## Example flow

A full pass through Rip Sort, using the MKVs from a single-disc rip and that disc's extras listing:

1. **MKVs from MakeMKV.** Unnamed title files, ready to import.
   ![MKV files from MakeMKV, named by title number](docs/screenshots/01-source-rip-folder.png)
2. **Open rip folder.** Rip Sort loads every clip and reads its runtime.
   ![Clips loaded into Rip Sort, sorted by runtime](docs/screenshots/02-clips-loaded.png)
3. **Find the disc's extras listing**, for example on DVDCompare.
   ![An extras listing on DVDCompare.net](docs/screenshots/03-dvdcompare-listing.png)
4. **Match pasted extras.** Paste the listing in.
   ![The Match pasted extras dialog with a pasted listing](docs/screenshots/04-match-pasted-extras.png)
5. **Review runtime matches** found within two seconds of the listed time.
   ![Reviewing runtime matches against the pasted listing](docs/screenshots/05-review-runtime-matches.png)
6. **Confirm compilations.** Rip Sort flags a "Play All" clip that covers several listed extras and lets you choose the compilation or the individual clips.
   ![Choosing between a Play All compilation and its individual clips](docs/screenshots/06-play-all-compilation.png)
7. **Resolve anything left over** manually, with a candidate still offered where one exists.
   ![Reviewing a remaining unmatched clip](docs/screenshots/07-review-remaining-matches.png)
8. **Check the result.** Every clip is named and categorized, and the duplicates picked up by the compilation are marked Skip.
   ![All clips named, categorized, and ready to export](docs/screenshots/08-ready-to-export.png)
9. **Review and export.** See the exact file plan, sizes, and free space before anything is copied.
   ![The export review dialog listing every file and its destination](docs/screenshots/09-review-export.png)
10. **Done.** A Jellyfin-ready movie folder, with extras sorted into their own subfolders.
    ![The exported movie folder with its extras subfolders](docs/screenshots/10-exported-folder.png)

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then open PowerShell in this folder on Windows and run:

```powershell
.\build.ps1 -Test
```

The script publishes `RipSort.csproj` as a single self-contained `bin\RipSort.exe` (about 50 MB). The code is in three projects: `Core` holds matching, naming, export and drafts with no UI, `RipSort.cs` is the Windows app, and `Check` is a console app that runs the self-test and eval against `Core`. The self-test exercises the export layout, multiple versions, and conflict detection using temporary sample files.

To score the matcher against real rips, run:

```powershell
.\build.ps1 -Eval
```

Each folder in `tests\cases` holds a pasted listing (`listing.txt`), the rip's file names and runtimes (`clips.txt`), and the right answer (`expected.txt`). The report lists every file the automatic pass gets wrong. It measures, so a low score does not fail the build.

The Avalonia app, which also runs on macOS, builds with `.\build.ps1 -Desktop` into `bin\desktop\RipSort.exe`. The Mac `RipSort.app` is built by GitHub Actions (`.github/workflows/build.yml`, using `packaging/macos/bundle.sh`), which also runs the self-test and eval on Windows and macOS for every push and pull request. Pushing a `v*` tag collects the Windows exe and both Mac zips into a draft release.

To collect a new case, run `.\build.ps1 -Dev` and use `bin\RipSortDev.exe` (or `bin\desktop\RipSortDev.exe`, the Avalonia app) for the rip. Once the clips are matched and named, **Save test case** (or export, which also saves one) writes a `<movie folder> - test case` folder next to the rip folder, with `listing.txt` (the pasted text), `clips.txt` (the runtimes read from the MKVs), `expected.txt` (the files as you left them) and `before.txt` (what the automatic pass picked). Check the lines `expected.txt` marks `check`, then move the folder into `tests\cases`.

## Reporting an issue

Include the Rip Sort release, Windows version, and steps to reproduce. If the issue involves matching, a short example with disc numbers and runtimes is enough to start. Check any draft or screenshots for personal paths before attaching them.
