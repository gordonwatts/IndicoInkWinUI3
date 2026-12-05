# Windows port checklist

Baseline: [IndicoInk main at 2ce5c20](https://github.com/gordonwatts/IndicoInk/tree/2ce5c20676d61c125e8a1ea14dc86c0eaed977b9).

## Implemented

- [x] Native x64 WinUI application, command-line event URLs, single-instance forwarding and window placement.
- [x] SQLite library, bookmarks, confirmed event deletion, isolated cache, Windows Credential Manager keys per origin, palette and extraction settings.
- [x] Indico import including nested contributions, inherited and linked materials, authentication and offline reopen. Removed talks and material URLs retain their local work.
- [x] Agenda days, parallel sessions, event/local time, filters, keyword search, bookmarks, annotation counts and source URL actions.
- [x] PDF, Google Slides PDF export, PowerPoint conversion via installed PowerPoint, remembered deck choice, bulk download, cancellation, progress and retry.
- [x] Continuous native PDF roll with on-demand page bitmaps, fit, pinch/toolbar zoom, native touch scrolling, page jump and resume. Pressure-aware editable strokes, erasing, note placement, movement and resizing, palette, thickness, and transactionally persisted undo/redo.
- [x] Talk notebooks, blank note pages, resizable reference pane and reference slide selection.
- [x] Event/talk Markdown with embedded annotated slide and notebook PNGs, source links and PDF link extraction. Save through a native file dialog.
- [x] Configurable webpage agenda extraction, source link validation, incremental-build filtering, PDF link menu, copy, download and linked-event opening.
- [x] Optional, read-only import of Electron conferences, bookmarks, deck choices, current page, editable annotations and cached PDFs. Repeat imports preserve edits and deletions. Imported notes start with native undo history.
- [x] Core regression checks for event mapping, persistence, refresh, history, deletion, redirected credentials, migration and webpage extraction.

- [x] Verify an updated PDF before switching cached versions. Replacement of annotated content requires an explicit decision. A failed fetch leaves the working copy available.
- [x] Exercise the library, editable text, undo/redo, offline restart, second notebook page, reference slide and combined Markdown export through the running WinUI application.
- [x] Verify native PDF rasterization and vector compositing. Verify conversion using installed desktop PowerPoint and a generated one-slide presentation.
- [x] Run real public Indico imports. The DIRAC meeting returned 5 talks. ACAT 2025 returned 244 agenda entries and 718 material associations, including shared materials.
- [x] Verify Windows Credential Manager with a temporary credential and confirm it can be deleted.
- [x] Build a self-contained portable release and an unsigned MSIX development package. Unpack the package, compare its executable, libraries and WinUI resources with the portable build, and pass the restart and both export checks using the unpacked executable. Benchmark both applications with fresh libraries. See the measurements in README.md.

- [x] Create the portable Windows 11 tablet ZIP. Extract it to a fresh folder, launch the extracted executable and verify PDF annotation and talk and conference exports.

## Remaining acceptance work

- [x] Reproduce pen drag scrolling a PDF using Windows synthetic pen input. Verify the fixed release saves a continuous stroke with changing pressure, holds the viewport steady, and scrolls on the following finger swipe. Repeat with `tests/WindowsSmoke.ps1 -Configuration Release -Digitizer`.
- [x] Confirm continuous drawing with the physical pen on the ARM tablet. The tablet owner verified the fix.
- [x] Reproduce the Ctrl+Z tooltip with pen hover after writing. Verify it stays off the slide in the extracted tablet ZIP while Ctrl+Z, Ctrl+Y and finger scrolling still work.

- [ ] On a pen-enabled Windows device, verify physical pressure response, inverted/barrel erasing, drag-to-edit, two-finger zoom and touch momentum. The user confirmed mouse drawing. The optional physical mouse-click check stopped before sending input because another window covered the target. Native ink compositing and keyboard-accessible note editing passed.
- [ ] Compare long-deck navigation speed, peak memory and pen latency on representative conference hardware. The reproducible measurement so far covers idle library memory.
- [ ] Exercise a private Indico event, a live Google Slides download and a real configured Responses endpoint. Redirect isolation, native key storage and the webpage extraction contract were tested with temporary or simulated credentials.
- [ ] Validate migration against a copy of a long-lived production library. The automated migration fixture covered legacy stroke payloads, notebook text, bookmarks, cache and repeat import behavior.
- [ ] Test signed installation, upgrade and uninstall on a clean Windows machine with a distribution signing identity.

## Interaction audit

- [x] Compare notebook growth, PDF link targets, pen color selection and command layout with the original viewer.
- [x] Verify the final portable executable. Activate a PDF link from Pen, check rotated link bounds, use the page list and palette, annotate a reference slide from the notebook, restart, and export both written note pages and both annotated slides.
- [x] Check conference cards, day navigation, results, library and settings. Visually inspect the public ACAT timetable at 1440 and 740 pixels.

- [x] From a PDF hotspot on the portable build, open the saved conference in IndicoInk and separately open a link in the default browser. A loopback HTTP listener received the browser request.
- [ ] Repeat PDF link copying on a regular interactive desktop. The automated desktop refused clipboard access during a repeat test.
- [x] Record the source comparison and acceptance evidence in [UX-AUDIT.md](UX-AUDIT.md).

## Text and export follow-up

- [x] Reproduce right-edge clipping when the PDF bitmap is wider than the requested export width. Verify full slide bounds and ink placement at three raster scales, inspect both Markdown exports, and confirm both corner markers and the typed annotation are visible in MarkView 0.3.31.

- [x] Replace the modal Add text command with an inline Text tool, editing, move and resize grips, explicit deletion and keyboard support.
- [x] Verify suggested talk and conference export filenames in the actual Windows dialogs, including Cancel and saving the defaults unchanged.
- [x] Check that a multiline exported note remains legible on a dark slide and fits near the page edge.
- [x] Verify that switching days and returning from a talk notebook both restore the reading position on the ACAT timetable.
- [ ] Replay the final coordinate placement, resize, drag and editor keystrokes on an unobstructed desktop. The original packaged test passed. The running Windows test covers inline editing, full-page target bounds, persistence and export. See the gesture-level evidence and remaining original scenarios in [UX-AUDIT.md](UX-AUDIT.md).
