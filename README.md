# IndicoInk for Windows

IndicoInk is a native WinUI 3 desktop app for browsing conference agendas, writing on slides and exporting annotated talks. It runs as a single Windows process and renders PDFs with Windows.Data.Pdf. It uses Windows Credential Manager for Indico and agenda-extraction keys.

## Run

Open `artifacts/IndicoInk-x64/IndicoInk.exe` after publishing, or run from source on x64 Windows with the .NET 10 SDK and Visual Studio Windows application development tools.

```powershell
dotnet build IndicoInk.slnx -c Release
dotnet run --project src/IndicoInk -c Release
```

Paste a conference URL in **Library**. You can also pass the URL on the command line.

```powershell
.\artifacts\IndicoInk-x64\IndicoInk.exe --indico-url=https://indico.cern.ch/event/1488410/
```

The agenda opens the preferred deck when you select a talk. **Details** exposes the other materials, notebook, bookmark and contribution link. **Download talks** prepares the conference for offline use. PowerPoint attachments require an installed desktop copy of Microsoft PowerPoint for the initial conversion. Already cached slides work offline.

Use the pen or mouse to write and touch to scroll or pinch. The **Text** tool places a note at the tapped location. **Add text** also works from the keyboard. Drag existing text to move it or drag its right edge to resize. Right-click a PDF link for its actions. **Page links** lists the links on the current page. **Notebook** opens a separate writing surface beside a cached reference deck. **Export talk** and **Export notes** create a single Markdown file with inline PNGs of only the annotated pages.

## Local data and migration

The portable app stores its library in `%LOCALAPPDATA%\IndicoInk.Native`. **Settings → Open data folder** opens the active location. Set `INDICOINK_NATIVE_DATA` to use a separate profile. To back up the editable library, close the app and copy the entire data folder, including its deck cache.

**Settings → Import from Electron** opens an existing `indicoink-persistence.sqlite3` database read-only. The import copies conference metadata, bookmarks, selected decks, cached PDFs, current page, pen strokes, typed notes and notebooks. Keep the adjacent `deck-cache` folder with the database when importing a backup. Repeating an import preserves native edits and deletions. Imported work starts with a fresh undo history and fit-width zoom. Enter credentials in the native app. It keeps keys in the Windows user's credential store, separate from the database and backups.

A refresh preserves annotated material that disappeared upstream. **Details → Check for updated slides** compares the downloaded content with the cached PDF and asks before replacing an annotated version. Ordinary webpage agendas use a configurable Responses endpoint. The app asks before sending the agenda page and previous talk identifiers, titles and times for extraction.

## Build a portable app and MSIX

```powershell
pwsh -NoProfile -File scripts/Package.ps1
```

The script produces a self-contained portable folder and an unsigned x64 MSIX development package under `artifacts`. Launching the portable executable requires no installation. The package uses a distinct preview identity. Production distribution requires a signing identity. [Microsoft's unsigned MSIX documentation](https://learn.microsoft.com/en-us/windows/msix/package/unsigned-package)

## Checks

```powershell
dotnet run --project tests/CoreChecks -c Release
dotnet run --project tests/NativeChecks -c Release
dotnet run --project tests/NativeChecks -c Release -- --powerpoint
pwsh -NoProfile -File tests/WindowsSmoke.ps1 -Configuration Release
```

The Windows UI smoke test creates its own temporary conference and cache. It exercises annotation, undo, redo, restart, offline reopen, the native save dialog, notebook reference pages and Markdown export. Its optional `-Pointer` switch also exercises a mouse stroke on an unobstructed interactive desktop.

The [parity checklist](TODO.md) tracks the implemented features and remaining acceptance work against [Electron main at 2ce5c20](https://github.com/gordonwatts/IndicoInk/tree/2ce5c20676d61c125e8a1ea14dc86c0eaed977b9).

## Memory comparison

These are medians from three launches of each x64 release on the same machine, alternating launch order and using a fresh, empty library each time. The script sampled the full process tree six seconds after launch.

| Measurement | WinUI 3 | Electron |
| --- | ---: | ---: |
| Processes | 1 | 4 |
| Private committed memory | 92.4 MiB | 214.4 MiB |
| Working set, summed over processes | 132.8 MiB | 358.8 MiB |

The native app used about 57% less private memory in this workload. Summing working sets can count shared memory more than once. The comparable measurement here is library memory. Startup speed, pen latency and peak memory on long decks need separate measurements.

```powershell
pwsh -File scripts/CompareMemory.ps1 -Electron <reference-exe> -Native <native-exe>
```
