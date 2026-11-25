# Windows port checklist

Reference: [IndicoInk main at 2ce5c20](https://github.com/gordonwatts/IndicoInk/tree/2ce5c20676d61c125e8a1ea14dc86c0eaed977b9). Use the released branch as the behavior baseline. Retain offline notes and stable contribution and deck identities across refreshes.

- [ ] Launchable x64 WinUI 3 application, shortcut and external event URL, window placement.
- [ ] SQLite conference library, recent events, confirmed deletion, cache isolation, settings and Windows credential storage.
- [ ] Indico public/private import, nested and standalone contributions, inherited materials, linked agendas, time zones and safe refresh.
- [ ] Day agenda and parallel sessions, search, bookmarks, annotated talks, session details and source links.
- [ ] PDF, Google Slides and PowerPoint, deck selection, cancellable download, bulk offline caching and retry.
- [ ] Continuous PDF viewer, fit/zoom/pan, jump to page, pressure ink, barrel/inverted eraser, colors and thickness, editable/movable/resizable text, durable undo/redo, resume.
- [ ] Notebook per talk, with and without a reference deck, note pages and reference slide numbers.
- [ ] Event and talk Markdown export with inline annotated slides, notebook pages and PDF links.
- [ ] Webpage agenda extraction through a configurable Responses endpoint.
- [ ] PDF link actions, incremental build filtering, annotated deck replacement resolution.
- [ ] Optional read-only import of existing Electron notes and cached slides.
- [ ] Installable package, startup and memory measurements, automated restart and export checks, pen/touch hardware checks.
