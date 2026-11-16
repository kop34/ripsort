# Rip Sort

Rip Sort is a portable Windows app that organizes DVD rips you already have. It copies selected MKVs into a movie folder with named extras and selectable versions for Jellyfin. Rip Sort is an independent project.

## Download and run

Download `RipSort.exe` from this repository's Releases page and run it on Windows. The app uses Windows Forms on .NET Framework. Install VLC in its standard Windows location if you want clip previews.

1. Open a folder containing MKVs. Use **Add disc folder** to add the rest of a set in disc order.
2. Enter the movie folder name and mark each cut as **Main feature**. For multiple cuts, enter a unique label for each in **Extra name / version label**.
3. Name and categorize the extras. **Match pasted extras** accepts a text listing with runtimes and works offline. Use **Auto-categorize** to assign categories from recognizable names.
4. Select **Review and export** to check paths, file sizes, and conflicts. The default destination is `C:\video`. Use **Change destination** to choose a different folder. Rip Sort copies the selected files and keeps the originals.

## Example listing

Paste the extras section for the specific edition you ripped. Here is a fictional example:

```text
DISC ONE
Theatrical Trailer (1:42)
Making of the Film (8:15)
DISC TWO
Cast Interview (12:20)
```

Rip Sort matches by disc and runtime. Review near matches and possible compilations before applying them. Runtime matching and percentage previews depend on Windows being able to read the MKV durations. You can always name and categorize files manually.

## Build from source

On Windows, open PowerShell in this folder and run:

```powershell
.\build.ps1 -Test
```

The script uses the Windows .NET Framework C# compiler and writes `bin\RipSort.exe`. The self-test exercises the export layout, multiple versions, and conflict detection using temporary sample files.

## Reporting an issue

Include the Rip Sort release, Windows version, and steps to reproduce. If the issue involves matching, a short example with disc numbers and runtimes is enough to start. Check any draft or screenshots for personal paths before attaching them.
