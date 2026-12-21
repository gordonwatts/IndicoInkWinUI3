# IndicoInk maintenance review

Reviewed [main at c2ff049](https://github.com/gordonwatts/IndicoInkWinUI3/tree/c2ff049c522678bfb42cb4f79ca87825ef9b5064) for #27. This is a source review of that revision. The examples below use its paths and line numbers. Recheck any code touched by the open correctness and UI PRs before starting a refactor.

**Start with the two rules shared by the app and MCP server, then isolate agenda filtering.** Each of the first three changes can ship independently, with no database migration, new dependency, file format change or UI redesign. Effort estimates include characterization tests. Risk estimates reflect the cost of an unintended behavior change.

| Rank | Smallest useful change | Benefit | Effort | Regression risk |
| --- | --- | --- | --- | --- |
| 1 | Resolve the annotated PDF path in one place | High | Small | Medium |
| 2 | Centralize the default library path | Medium | Small | Low |
| 3 | Test the agenda's filtering and sorting outside the view | High | Medium | Low |
| 4 | Reuse the Electron database fixture | Medium | Small | Low |
| 5 | Separate choosing sync files from executing a sync | High | Medium | Medium |
| 6 | Share temporary file handling for desktop saves | Medium | Small | Medium |
| 7 | Check the portable and installed app payloads in one place | Medium | Small | Low |

## 1. Resolve the annotated PDF path once

[Desktop export](src/IndicoInk/Export.cs#L60-L83) and [MCP capture](src/IndicoInk.Mcp/Program.cs#L72-L92) both know when a deck of unknown version may use the legacy cache. A change to [cache naming and selection](src/IndicoInk.Core/Library.cs#L252-L299) currently requires checking both callers. A mistake can put old handwriting over a newer slide.

Extract a Library method that takes the annotated book and returns its candidate path. Preserve the distinction between an exact revision, an unknown revision with no selected hash and an unknown revision after a different PDF becomes current. Exclude notebooks at the caller. Keep existence checks and error handling with each exporter. The desktop can draw annotations alone. MCP requires cached bytes and takes a [read snapshot](src/IndicoInk.Core/Library.cs#L163-L170) before rendering. Those differences are intentional.

**Verify** with a table of known and unknown versions, both with and without a selected replacement. Compare selected paths before and after a restart. Exercise the [two-profile legacy ink case](tests/CoreChecks/SyncChecks.cs#L254-L320) and [MCP replacement case](tests/McpChecks/Program.cs#L78-L88). Compare extracted PNG pixels and slide labels, ignoring generated filenames and timestamps. Coordinate with #20 and #25.

## 2. Give both processes the same library path rule

[Application startup](src/IndicoInk/App.xaml.cs#L14-L32) and [server startup](src/IndicoInk.Mcp/Program.cs#L9-L14) each read `INDICOINK_NATIVE_DATA` and construct the same local fallback. A future rename could make the server appear to have lost the user's conferences. Put the existing expression in a small Core function. Keep the app instance lock, process lifetime and per-request database connections with their current owners.

**Verify** the existing unset, empty and explicit override cases, including spaces. Use a disposable override to save through one process and read through the other, following [McpChecks](tests/McpChecks/Program.cs#L12-L48). Avoid opening a real profile during the test.

## 3. Extract one agenda query

[AgendaPage and Populate](src/IndicoInk/Agenda.cs#L41-L125) mix display-time conversion, day selection, filtering, ordering, empty states and control creation. The [sync refresh callback](src/IndicoInk/Agenda.cs#L439-L457) replaces some captured inputs, while a bookmark click mutates a set and rebuilds results. Testing a search or ordering change requires a window.

Extract a function over already converted talks, list name, day, filter, query, bookmarks and annotated IDs. Return ordered talks. Leave date conversion, control state, scroll offsets, focus and navigation in the view. Avoid adding a view-model framework just for this extraction.

**Verify** the exact ordered IDs before and after extraction for simultaneous talks, equal titles, a local-midnight boundary, an empty day, removed talks and a whitespace-padded search. Preserve current-culture matching and the distinction between day filters and all-day saved lists. Run the [Windows smoke scenarios](tests/WindowsSmoke.ps1#L427-L488) and the position checks from #35 after it lands.

## 4. Reuse a small Electron fixture

[PortChecks](tests/CoreChecks/PortChecks.cs#L12-L68) embeds the legacy schema and seed rows together. [Electron import](src/IndicoInk.Core/ElectronImport.cs#L38-L113) also depends on adjacent cache directories, source IDs and missing optional columns. Every new migration case has to reconstruct these assumptions. #20 and #24 exercise related variants.

Extract the test-only empty schema and basic conference seed. Let each test supply its own decks, marks and cache bytes, including the deliberate absence of a cache. Keep the historical schema independent of the current app schema. Use a small shared fixture source file if the native suite needs the same seed.

**Verify** byte-identical source files, imported counts, bookmark state and marks before and after reimport, restart and deletion. Keep real SQLite and Windows PDF tests where they exercise database and rendering behavior.

## 5. Separate sync queue selection from I/O

[Folder monitoring](src/IndicoInk/FolderSyncSchedule.cs#L62-L149) and [SyncFolder](src/IndicoInk/SyncSettings.cs#L151-L268) share the queue, known IDs, scan flags and last-read cursor across partial classes. Understanding a retry requires following a timer, a folder exchange, two checks for an active reader and the [database task](src/IndicoInk/FolderSyncSchedule.cs#L185-L214).

First extract only the deterministic selection of up to eight files after the previous cursor, including wraparound. Keep cursor updates, cancellation, UI dispatch, the second reader-state check after I/O and the transaction boundary where they are. Preserve the separate [local history path](src/IndicoInk.Core/Library.cs#L472-L535) and [incoming merge path](src/IndicoInk.Core/Library.Sync.cs#L311-L371). Local undo must publish its changes. An incoming change must not echo back as a fresh edit.

**Verify** empty, one-file and nine-file queues, missing and last cursors, repeated failures and a reader opened while a batch is in flight. Run [SyncChecks](tests/CoreChecks/SyncChecks.cs#L8-L83) with duplicate delivery and restart. Assert that a deferred batch applies when the reader closes and that no duplicate edit is published.

## 6. Share desktop save cleanup only

[Link downloads](src/IndicoInk/SlideLinks.cs#L99-L115) and [desktop Markdown export](src/IndicoInk/Export.cs#L29-L42) both write beside the destination, replace the selected file on success and [delete the temporary file](src/IndicoInk/Export.cs#L108-L118). Changes to failure handling otherwise require two reviews. Extract a helper that owns the sibling temporary path and final move, with a callback that fully closes its writer first. Preserve each caller's cancellation points.

**Verify** success with an existing destination, write failure, cancellation during I/O and a locked destination. Compare the prior bytes and check for leftover temporary files. Keep [MCP output](src/IndicoInk.Mcp/Program.cs#L94-L158) separate. It refuses overwrites and owns a sibling directory of images, so it has a different cleanup contract.

## 7. Check the package layout at the handoff

[Portable publishing](scripts/Package.ps1#L7-L23) creates the app and nested MCP server. [MSIX staging](scripts/PackageRelease.ps1#L9-L31) adds resources to that folder. [Client registration](src/IndicoInk/McpSettings.cs#L15-L30) depends on the executable location and installed alias. A path change spans two scripts and the running app.

Add a read-only PowerShell assertion for the expected app executable, PRI and MCP executable before ZIP creation, then check the staged resources and manifest architecture before packing. Keep release gating, signing and portable publishing separate. The [normal workflow](.github/workflows/windows.yml#L8-L25) and [release workflow](.github/workflows/windows-release.yml#L17-L29) also differ in MCP test coverage. Reuse the same test invocation when next editing those jobs.

**Verify** both architectures and a temporary fixture missing each required file in turn. Compare ZIP entry names and unpacked MSIX paths and check that the portable archive still excludes release-only branding. No signing credentials are needed to test the path assertions.

## Scope

This review proposes follow-ups only. Existing correctness issues retain their own acceptance criteria. The review did not exercise live provider delivery, physical input, an installed package or a release signing operation.
