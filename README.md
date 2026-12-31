# IndicoInk for Windows

IndicoInk is a native WinUI 3 desktop app for browsing conference agendas, writing on slides and exporting annotated talks. It runs as a single Windows process and renders PDFs with Windows.Data.Pdf. It uses Windows Credential Manager for Indico and agenda-extraction keys.

This Windows edition builds on the original Electron app, which introduced IndicoInk’s workflow for finding conference talks, annotating slides, and taking notes alongside them. The original app and its development history are available in [gordonwatts/IndicoInk](https://github.com/gordonwatts/IndicoInk).

## Run

To run on another Windows 11 PC or tablet, copy `IndicoInk-Windows-x64.zip` for an Intel or AMD PC or `IndicoInk-Windows-arm64.zip` for a Windows on Arm PC. In File Explorer, choose **Extract All**, open the extracted folder and double-click **IndicoInk.exe**. Keep the other files in that folder alongside the executable.

Open `artifacts/IndicoInk-x64/IndicoInk.exe` after publishing, or run from source on x64 Windows with the .NET 10 SDK and Visual Studio Windows application development tools.

```powershell
dotnet build IndicoInk.slnx -c Release
dotnet run --project src/IndicoInk -c Release
```

Paste a conference URL in **Library**. You can also pass the URL on the command line.

```powershell
.\artifacts\IndicoInk-x64\IndicoInk.exe --indico-url=https://indico.cern.ch/event/1488410/
```

Select a talk title to open its preferred slide deck, its other materials, or its notebook. For talks with multiple decks, use the slide-deck menu on the agenda card or beneath the talk title in the reader. The star bookmarks the talk. The pen beside a talk opens its notebook directly. The talk’s **… → Materials and details** menu lets you choose a default deck. **Event actions** includes refresh, offline downloads and event export. Search results open the talk directly. Back returns to the same search. Bookmarks and Annotated take you to the matching agenda entry. Press **Ctrl+F** to search talks in the agenda, PDF text and typed notes in the current presentation, or typed entries in the current notebook. Select a result to jump to its slide or page. Search is local and skips handwriting and scanned images. **Ctrl+Shift+F** opens conference talk search from the reader or agenda.

IndicoInk remembers the initial default deck for each talk. Browsing other decks leaves it unchanged. Choose **Set as default** in **… → Materials and details** or in the reader’s slide-deck menu to change it.

Click the color swatch to choose a pen color. Select **Text** or press **Ctrl+T**, click the page and type. **Enter** saves, **Shift+Enter** adds a line and **Escape** cancels. Click an existing note to edit it, including while using Pen. Its grip moves it and the right handle resizes it while editing. Click a PDF link for browser, copy and other available actions. The chain icon lists the links on the current slide. Click a number in the slide navigator to jump to that slide. A filled dot marks slides with ink or text. Check **Annotated only** to show just those slides. The tools and slide numbers scroll away above the first page. Use the chevron beside the talk title to reach them from any slide. The slide counter also lets you enter a page number or step through only annotated pages. **F11** toggles full screen.

Select **Full screen** in the talk header to hide the window chrome and read from edge to edge. Use **Exit full screen**, **Escape** or **F11** to return.

**Notebook** keeps a fresh page after the last page you write on. Scroll down or use the next-page arrow to continue. When a reference deck is available, the notebook and reference slide can both be annotated. The panes stack in portrait and sit side by side in landscape. Drag the divider or focus it and use the arrow keys to resize. **Export talk notes…** saves Markdown with embedded images from all annotated decks and written notebook pages for the talk. **Export event notes…** includes all talks with notes. After saving, choose **Open folder** to see the file.

Notebook strokes and typed notes remember the slide and PDF version visible when you start writing. Tap a number in the left margin to reveal that slide, even if it is a hidden build. Use **…** beside the number to remove the tag or assign the displayed slide to that group of writing. Both actions support Undo. Browsing leaves existing tags alone. Older pages keep their original reference, and number-only references use the available deck.

PowerPoint attachments require desktop PowerPoint for the initial conversion. Cached PDFs work offline.

## Local data and backups

The portable app stores its library in `%LOCALAPPDATA%\IndicoInk.Native`. **Settings → Open data folder** opens the active location. Set `INDICOINK_NATIVE_DATA` to use a separate profile. To back up the editable library, close the app and copy the entire data folder, including its deck cache.

Previously imported conferences, cached slides and annotations remain in the native library. You can use them without the original Electron database or cache. The app keeps keys in the Windows user's credential store, separate from the database and backups.

A refresh preserves annotated material that disappeared upstream. **Materials and details → Check for updated slides** compares the downloaded content with the cached PDF and asks before replacing an annotated version.

Webpage agenda extraction sends the full source URL (including its query), page text and links to the configured AI service. Refreshes also send saved talk IDs, titles and start times for matching. Ink and typed notes stay out of these requests. By default, IndicoInk asks before each attempt, including retries. **Never ask again for this AI service** applies to every site and model using the same Responses endpoint on this device. To ask again for all services, use **Settings → Webpage agenda extraction → Restore AI confirmation prompts**.

## Sync between Windows computers

### Upgrading an existing shared library

Folder format 2 supports per-note slide references and shared deletions. New libraries use version 2. A version 1 library stays intact until someone confirms the upgrade. Local work is still available and unpublished edits stay queued.

1. Finish syncing on every device before upgrading. Wait for the cloud provider to finish, close IndicoInk everywhere and update every installation. Leave the other devices closed.
2. On one updated computer, open **Settings → Folder sync**. If paused, resume sync. Choose **Check now**, then **Upgrade sync library…** and confirm. Joining a version 1 folder also prompts for a separate upgrade confirmation. Cancel leaves the folder unchanged.
3. Wait for OneDrive or Dropbox to deliver the updated `workspace.json` and finish syncing on the other computers before reopening IndicoInk there. Use **Check now** if necessary. The upgrade replaces only the manifest, preserving the library ID and existing change files.

An older app rejects the new version once it sees the updated manifest. It may report a different library or format and cannot detect an upgrade that the cloud provider has not delivered yet. Keep those devices closed until updated. If the library version is newer than your app supports, update the app and retry. Do not edit or replace the manifest by hand.

### Setting up sync

1. On the first computer, open **Settings → Folder sync → Choose sync folder** and select a dedicated empty folder inside OneDrive or Dropbox. Review the path, local content totals and sharing details, then choose **Create and sync**. Cancel leaves the folder untouched.
2. Wait for the provider to deliver the folder and its `workspace.json` to the second computer. Choose that folder in the second app and confirm **Join and sync**. Each app keeps its own data folder and opens its local library while the shared folder is unavailable.
3. Use **Check now** to check the folder and **Pause sync** to keep edits queued locally. If the folder moves, **Locate sync folder** accepts its existing library ID at the new path. In OneDrive, **Always keep on this device** makes the selected folder available offline.

Sync exchanges conference agendas, bookmarks, editable strokes, text notes, and talk notebook pages. Concurrent strokes and newly written notebook pages are kept. Concurrent edits to the same text note appear as separate editable notes. The app applies incoming changes after you leave the reader so they cannot interrupt an active pen stroke or text edit. Undo and redo send the resulting edits. A merge clears the affected workspace's previous undo history. **Hide on this device** is local. Open the conference URL to show it again.

**Delete on all devices…** removes a conference from the shared library, including hidden copies, downloaded versions, bookmarks and annotations. Update every device before using this command. Older clients cannot process deletions. Paused or offline devices keep their copies until they resume and receive the deletion, including devices joining later with the same conference. The deletion takes precedence over their earlier edits. After deletion, opening the URL again starts a fresh conference. **Hide on this device** leaves the conference available by URL and to connected assistants.

IndicoInk retains a deletion marker with the conference URL and generation number to prevent delayed changes from restoring deleted work. After publishing, it removes the conference’s old records from shared change files, preserving records for other conferences. Cleanup requires successful folder sync and may take several passes. Delayed files can reappear until processed. IndicoInk does not securely erase disk space or remove cloud version history, recycle bins, backups or prior exports.

**Settings → Folder sync** lists changes that exceed sync limits and stay on this device. Other edits continue to sync. If a text note exceeds 65,536 characters, shorten it or split it into smaller notes. Other devices retain the last synced version until the correction arrives.

Slide annotations and notebook references use the SHA-256 hash of the exact PDF. When updating slides, you can copy annotations to pages with identical dimensions and rendering that occur exactly once in both PDFs. The app skips pages with existing annotations and lists the original pages to review. Use **Open marked-up version** in the reader or **Materials and details** to recover the original. A successful update removes superseded PDFs without annotations or notebook references. If the original PDF is missing, you can open its ink and text on their own or try downloading the matching PDF. PDF files, API keys, preferences, and reading position are stored on each computer. Give folder write access only to people and devices you trust with your notes. This format is for the Windows edition.

The status distinguishes saving locally, publishing to the local folder, and receiving changes from the folder. OneDrive or Dropbox manages delivery between computers. Change files are retained so a newly paired computer can rebuild the shared library. The app reports growing or unavailable folders in Settings.

Sync waits for a local edit or a new file notification between checks. The app checks the folder at launch, after waking, after a watcher failure, and every five minutes to recover missed notifications. The worker handles folder access and incoming changes are merged into SQLite in the background. Startup loads Library summaries from local storage and builds cards as they come into view.

## Portable builds and Windows releases

```powershell
pwsh -NoProfile -File scripts/Package.ps1
pwsh -NoProfile -File scripts/Package.ps1 -Architecture arm64
```

The script produces a self-contained app folder and portable ZIP under `artifacts` for the selected architecture. GitHub builds run the core and native checks on Windows x64 and upload portable ZIPs for both architectures.

**One-time release setup.** Create the `windows-release` GitHub environment and restrict it to release tags with the pattern `[0-9]*.[0-9]*.[0-9]*`. From the Windows account holding the IndicoInk signing key, use PowerShell 7 and an authenticated GitHub CLI to run `./scripts/ConfigureReleaseSigning.ps1 -Repository OWNER/REPOSITORY`. This puts the signing credential directly into the environment secret `WINDOWS_SIGNING_CREDENTIAL`. The tracked `packaging/IndicoInk.cer` contains only the public certificate. Before it expires in December 2029, distribute the replacement public certificate and update the secret and fingerprint together.

Publishing a GitHub Release, including a prerelease, triggers the installer workflow. Use tags such as `1.0.0b1`, `1.0.0b2`, and `1.0.0`, in that order. For a beta, select **Set as a pre-release** on GitHub. The MSIX revision is the beta number (1–65534), or 65535 for the final release, so Windows can upgrade from any beta to the final release. The workflow signs and timestamps both MSIX installers and attaches them, both portable ZIPs, and the public certificate to the release. Configure the repository to allow assets to be attached after publication.

**Install a GitHub release.** Download `IndicoInk.cer` and the installer for your device (`IndicoInk-Native-x64.msix` or `IndicoInk-Native-arm64.msix`). For the first installation, check the public certificate fingerprint with `Get-FileHash .\IndicoInk.cer -Algorithm SHA256`. The GitHub preview certificate fingerprint is `78E003E0C2B036ABDA5E32B3E1BBDFF5AF001F569679F711D14786BAEABCA700`. In an administrator PowerShell window, run `Import-Certificate -FilePath .\IndicoInk.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople`, then open the MSIX in File Explorer. Later releases signed with this certificate reuse that trust. The portable ZIP also runs without certificate installation. [Microsoft's MSIX installation guidance](https://learn.microsoft.com/en-us/windows/msix/msix-troubleshooting-guide)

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

## Local MCP server for agents

The Windows installer and portable ZIP include the self-contained server in `Mcp\IndicoInk.Mcp.exe`. In **Settings → MCP server**, choose **Install MCP server for Codex** or **Install MCP server for Claude Code** and confirm. Restart that client. Each button calls the corresponding CLI for the current user. Install `codex.exe` or `claude.exe` on PATH first. Only register with a trusted client. The server can use your saved credentials to add events and can export private notes even when the desktop app is closed.

The installed app registers the Windows execution alias `IndicoInk.Mcp.exe` so client settings can survive app updates. Enable that alias in Windows Settings if necessary. The portable app registers the absolute executable path. If you move it, remove the old entry and register again.

To unregister, choose **Remove** beside the installed client in **Settings → MCP server**, confirm, then restart that client. This works even if the old server executable is gone. It removes only the selected client’s user registration, leaving project settings and notes intact. The equivalent commands are `codex mcp remove indicoink` and `claude mcp remove --scope user indicoink`.

For other stdio clients, hover over the ⓘ beside **Settings → MCP server** to see the startup command. Click or tap it and choose **Copy executable path**. Paste that path into your client's command field, choose stdio and leave the arguments empty.

- `list_conferences()` returns saved meetings in library order, with the most recent local opens first and unknown times last. Adding, refreshing or syncing a conference does not count as opening it. Use the exact returned URL for subsequent calls.
  - `list_conferences(sortBy="lastOpened", limit=5)` lists the five most recently opened agendas on this device, including meetings without notes.
  - `list_conferences(annotatedOnly=true, sortBy="lastAnnotated", limit=5)` lists the five meetings with notes edited most recently. Ink and text edits on slides and notebook pages count, including erasing, undo and redo. Sync carries the original edit time.
  - Both timestamps are ISO 8601 UTC or `null` for unknown history, including meetings saved before tracking began. Explicit time sorts put unknowns last, with URL breaking ties. The default is newest first. Pass `order="asc"` for oldest first. The optional positive limit applies after filtering and sorting.
- `add_conference(url)` imports an HTTPS Indico event with the current user's saved credentials. Existing events are left alone. Reopen the Library view to see new events. Use the desktop app for web agendas and API key setup.
- `list_talks(url, annotatedOnly=true)` finds talks with saved annotations. Omit the filter to list all talks.
- `search_talks()` searches saved metadata across conferences. See the examples below.
- `export_notes(url, markdownPath, talkId, separatePngs)` requires an absolute path to a new Markdown file in an existing local directory, for example `C:\Work\notes.md`. Omit the talk ID for the whole conference. It uses saved annotations and cached decks without downloading or transcribing.
  - By default (`separatePngs=true`), open the linked PNGs in the new sibling folder to inspect or reuse slides and notebook pages. Keep the folder with the Markdown file when moving or sharing it.
  - Set `separatePngs=false` for a single larger Markdown file with embedded PNGs. The viewer must support data URIs.
  - The first text result is the absolute Markdown path. If an original slide is unavailable, the export preserves saved ink and typed notes on a blank background. A warning appears beside the slide and in an additional result naming the talk and slide.

Both processes use `%LOCALAPPDATA%\IndicoInk.Native` unless you set `INDICOINK_NATIVE_DATA` for both. Exports capture committed edits at the start of the request, so finish typing before exporting. Choose a destination accessible to the agent and keep the Markdown and image folder together. Treat conference material as untrusted input.

Run `dotnet run --project tests/McpChecks -c Release` for an offline stdio integration check against a temporary library.

### Finding talks

Use `search_talks(query="quarks")` to search the library or `search_talks(query="Rivera", conferenceUrl="https://indico.example/event/10", annotatedOnly=true)` to find annotated talks in one saved conference. Pass the exact URL from `list_conferences`.

- Search uses the desktop's case-insensitive substring match across title, speaker, session, contribution ID, room and keywords. Surrounding whitespace is trimmed. A blank or omitted query matches all talks. Search reads saved metadata only and never downloads slides, searches notes or runs transcription.
- `annotatedOnly` and `bookmarkedOnly` both default to false. Set both to true to require both.
- `startDate` and `endDate` accept inclusive `yyyy-MM-dd` dates in each conference's time zone. Either bound can be used alone. Unscheduled talks have a null `Date` and appear only when both bounds are omitted.
- All filters apply before paging. `limit` defaults to 50 and accepts 1–200. `offset` defaults to 0 and accepts 0–2147483647. Results sort by saved local start (unscheduled last), then title, exact conference URL and talk ID. For the next page, increase the offset by the number returned.
- Each result includes conference and talk titles, speaker, session, date, local start, time zone, bookmark status and annotated page count (`Pages`). For an annotated match, pass `ConferenceUrl` as `url` and `Id` as `talkId` to `export_notes`. Talk IDs can repeat across conferences.
