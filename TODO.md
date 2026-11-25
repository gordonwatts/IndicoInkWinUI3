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

## Remaining acceptance work

- [ ] End-to-end release checks for real mouse/pen/touch, slide zoom, save dialog, notebook entry and external services.
- [ ] Explicit user choice for changed content at the same slide URL.
- [ ] Validate the portable release and MSIX. Compare native and Electron process-tree memory and first-window time.
