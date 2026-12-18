# Plan: Rip Sort on macOS

Tracks [issue #2](https://github.com/kop34/ripsort/issues/2). Status: draft for discussion. Nothing here is implemented yet.

Line numbers below refer to `RipSort.cs` as of December 2026 and will drift as the code changes.

## Short answer on the Apple developer account

You do not need one to build a Mac app or to share it. A paid account ($99/year) only buys **notarization**, which lets the app open without a warning.

| | Without account | With account |
|---|---|---|
| Build and run on your own Mac | Yes | Yes |
| Run on Apple Silicon (M1+) | Yes, with an ad-hoc signature (`codesign -s -`), which is free and the .NET SDK can apply | Yes |
| Share via GitHub Releases | Yes | Yes |
| First launch for other people | macOS blocks it as "unverified developer". The user opens **System Settings → Privacy & Security → Open Anyway** once, or runs `xattr -dr com.apple.quarantine RipSort.app` | Opens normally |
| Mac App Store | No | Possible, but the sandbox would fight free folder access. Not worth it |

The plan targets the free route: an ad-hoc signed, unnotarized `.app` on GitHub Releases, with the "Open Anyway" steps in the README. Notarization can be added later without changing the code.

You also don't need to own a Mac to build it. GitHub Actions provides free macOS runners for public repositories. They can build, sign ad-hoc, package and run the self-test and eval. Someone still has to click through the UI on a real Mac before a release.

## What ties the app to Windows today

Matching, naming, export and drafts live in `Core` (`RipSort.Core`, `net10.0`, no UI). The Windows Forms app is `RipSort.cs` (`net10.0-windows`), and `Check` runs the self-test and eval against `Core`. `build.ps1` builds all three. The rows below were written before phase 2. Since phase 3, `Core` has no Windows-only calls: `Platform` and `Mkv` cover them.

| Area | Where | Mac problem | Replacement |
|---|---|---|---|
| UI: Windows Forms, a `DataGridView` and 7 modal dialogs | `Organizer : Form`, line 229 onward | Windows Forms does not run on macOS | A cross-platform UI (see below) |
| **Matching logic uses grid rows** | `FindGroupClips`, `ReviewMatches`, `RuntimeSeconds(DataGridViewRow)` and others work on `DataGridViewRow` | The matcher can't move to the new UI until it is separated from the grid | Pull out a UI-free core that works on `Clip` |
| MKV runtimes | `Shell.Application` COM, about line 736 | No COM on Mac, and Spotlight doesn't index MKV durations | Read the duration from the MKV (EBML) header directly: segment `Info → Duration × TimecodeScale`. This is a small reader with no dependencies, and it also stops relying on Windows Explorer's property handlers |
| Free disk space | `GetDiskFreeSpaceEx` P/Invoke, line 52 | kernel32 doesn't exist on Mac | `new DriveInfo(path).AvailableFreeSpace` |
| VLC preview | Looks for `Program Files\VideoLAN\VLC\vlc.exe`, line 263 | Different path | Also check `/Applications/VLC.app/Contents/MacOS/VLC` and `~/Applications/...`. Keep the same `--start-time` arguments |
| Default destination | `C:\video`, line 231 | Not a Mac path | `~/Movies` on Mac, keep `C:\video` on Windows |
| File name validation | `Path.GetInvalidFileNameChars()`, lines 125 and 1201 | On macOS this returns only `/` and NUL, so names that break on a Windows or SMB Jellyfin server would get through | Keep the Windows rule set on every OS, since exports often land on a NAS |
| Path joins | `TrimEnd('\\') + "\\"`, line 85 | Hardcoded separator | `Path.Combine`, `Path.DirectorySeparatorChar` |
| Icon | `assets/DiscLogo.ico`, `Icon.ExtractAssociatedIcon` | Mac needs `.icns` | Generate `DiscLogo.icns` from the PNG |
| Build | `build.ps1` calls the .NET Framework `csc.exe` | Windows only | SDK-style `.csproj` on .NET 10 (`dotnet build` / `dotnet publish`) |

The draft and settings storage under `Environment.GetFolderPath` already works across platforms. Check which `SpecialFolder` it uses so drafts land in `~/Library/Application Support/RipSort` on Mac.

## UI framework choice

**Recommended: Avalonia.** It is one C# codebase for Windows, macOS and Linux, has a real `DataGrid` with combo-box and checkbox columns, and builds from Windows without Xcode. Windows users would move to the same UI, so we maintain one app, not two.

Alternatives considered:
- **.NET MAUI (Mac Catalyst):** needs a Mac with Xcode to build, the result looks like an iPad app on the desktop, and it has no built-in data grid.
- **Eto.Forms:** native controls on each OS, but a smaller ecosystem and weaker grid editing.
- **Keep WinForms on Windows and add a separate Mac UI:** two UIs to keep in sync. Not recommended.

## Phases

Each phase ships on its own, and the Windows app keeps working throughout.

1. **Done: move to .NET 10 (first half of issue #2).** Add a `RipSort.csproj` targeting `net10.0-windows` with `UseWindowsForms`, replacing the `csc.exe` call in `build.ps1`. Same app, modern runtime, published as a self-contained single-file `RipSort.exe`. Note: this changes the download from "runs on any Windows with .NET Framework" to a larger self-contained exe.
2. **Done: extract the core.** The guide that follows the runtime matches (introductions, Play All compilations, remaining entries) is `MatchGuide.GuideRemaining`, which calls the UI back once per proposal. The Windows grid keeps each row's `Clip` up to date. Original plan: Create a `RipSort.Core` library (`net10.0`, no UI) holding `Clip`, `ExportPlan`, listing parsing (`SplitReleases`), runtime matching, compilation detection, naming and validation, and draft serialization. Rewrite the row-based matcher methods to work on clip lists and return proposals that the UI then shows. Move `--self-test` and `--eval` into a console or test project on `net10.0`, so they run on macOS and Linux CI straight away. The existing `tests/cases` eval score is the safety net: it should not drop during the refactor.
3. **Done: platform services.** `Mkv.ReadDuration` reads runtimes from the file header; on 429 MKVs it matched Explorer exactly, so Windows uses it too. `Platform` holds the default folder, the Windows file name rules (on every OS), and finding and starting VLC. Free space uses `GetDiskFreeSpaceEx` on Windows, which also takes `\\server\share` paths, and `DriveInfo` elsewhere. Not done: an `.icns` icon (phase 5) and a system-player fallback when VLC is missing. Original plan: Add the MKV duration reader, `DriveInfo` free space, a VLC locator per OS, a per-OS default destination and the fixed file name rules. All of these sit in Core or behind small interfaces, with unit tests. Tests for the duration reader can use a tiny MKV fixture.
4. **Done: Avalonia UI.** `Desktop/` (`RipSort.Desktop.csproj`, Avalonia 12, built with `.\build.ps1 -Desktop`) has the main window and every dialog of the Windows app, in code like `RipSort.cs`. It shares the draft folder, so drafts carry over between the two apps, and `--draft <file>` points it elsewhere for trying it out. `MatchGuide.GuideRemaining` now awaits each review, since Avalonia dialogs are asynchronous. Checked on Windows: loading a draft, runtimes, Auto-categorize, saving the draft, the export review and the folder picker. Not checked: the match dialogs by hand (the eval covers their logic), VLC playback, and anything on a Mac. Not done: a native Mac menu bar; the shortcuts are single keys, so they need no Cmd. Original plan: Port the main window (the clip grid, toolbar, Space-to-play shortcut and status bar) and the seven dialogs: resume draft, match pasted extras, review runtime matches, review one match / compilation, review remaining, review export and the destination picker. Use Avalonia's storage provider for folder pickers. On Mac, use Cmd for shortcuts and the native menu bar.
5. **Done: packaging and CI.** `.github/workflows/build.yml` builds Windows (WinForms exe and the Avalonia app) and macOS (`osx-arm64` and `osx-x64`) on every push and pull request, and runs the self-test and eval on both. `packaging/macos/bundle.sh` builds `RipSort.app` (`Info.plist`, `.icns` scaled from the 256 px logo), signs it ad hoc and zips it. A `v*` tag makes a draft pre-release with the Windows exe and both Mac zips; the README has the Gatekeeper first-run steps. Not done: notarizing, which needs a paid Apple Developer ID. Original plan: Add a GitHub Actions workflow with these jobs:
   - `windows-latest`: `dotnet publish -r win-x64` as a self-contained single file.
   - `macos-latest`: publish `osx-arm64` and `osx-x64`, assemble `RipSort.app` (`Info.plist`, `.icns`), run `codesign --force --deep -s -` and package it as a `.zip` or `.dmg`.
   - Both run the self-test and eval.
   - Attach the results to a GitHub Release, with Gatekeeper first-run steps in the README.
6. **Retire WinForms** once the Avalonia build reaches parity on Windows.

## Open questions

- Do you or a tester have access to a Mac (Apple Silicon or Intel) for hands-on checks before a release?
- Is Linux worth listing too? With Avalonia it costs little more.
- Should the VLC preview stay VLC-only, or also offer the system default player (`open` on Mac)?
