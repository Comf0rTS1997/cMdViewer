# cMdViewer: full documentation

The short overview is in the [README](../README.md).

A fast, lightweight Markdown viewer for Windows. It opens `.md` files in a native Windows 11 style window, renders everything the common Markdown flavours offer (including diagrams and math), and stays responsive on very large files. It is a viewer first: a file only changes when you open the editor and save, and when a file changes on disk it reloads and keeps your scroll position.



## Features

- **Markdown and GitHub Flavored Markdown** with the common extensions: tables (pipe and grid), task lists, footnotes, definition lists, alert blocks, abbreviations, citations, custom containers, figures, emoji shortcodes, auto-links, media links, math blocks, YAML front matter and generic attributes.
- **Diagrams**: Mermaid and Graphviz (`dot`) code fences render as SVG and follow the light/dark theme.
- **Math**: KaTeX for inline `$...$` and block `$$...$$` formulas.
- **Syntax highlighting** for fenced code blocks (highlight.js), with a copy button on every block.
- **Large files**: documents are split at safe block boundaries and streamed to the page section by section, so the first screen appears early, a progress bar shows the rest, and the window never blocks. Loading a new file cancels the previous load.
- **Very large files** (more than 50 MB of text): the page only holds the part you are reading, so a 100 MB document opens in about a second and the browser stays at a few hundred MB instead of several GB. The first screen appears at once and the status bar adds `large file, loaded on demand`. Chunks around the viewport load as you scroll and far ones are dropped again; the scrollbar covers the whole file, but its thumb and length are an estimate that settles as you read. In the background the file is indexed for search while a thin bar under the toolbar and `Indexing for search… N%` in the status bar show the progress; the outline fills at the same time and covers the whole file. Everything else (links, outline clicks, reload that keeps your place, back/forward) works as in a small file. Printing such a file still prints only the part that is loaded; a print of the whole document is planned.
- **Outline pane** listing the headings, with scroll-spy selection and click to jump.
- **Find in page** in a small box floating at the bottom centre of the whole window body (the middle of the app, across the outline, the editor and the page, not just the page), with match count and next/previous navigation; while the edit view is open, the editor marks every occurrence of the same term (ignoring case) in its own text, on the lines on screen only, within the first 4,096 characters of a line, so a match inside Markdown syntax that the page renders differently (for example across bold text) is found in the page but not marked in the editor; while it is open the end of the document gets extra room, so the last lines scroll clear of it. In a very large file find covers the whole file, not just what is loaded: what you type while it is still indexing waits (the box shows `Indexing… N%`) and runs when the index is done, and next/previous load the chunk with the match and scroll to it.
- **Zoom** with the keyboard, Ctrl + mouse wheel, or the zoom number in the status bar: it sits before the encoding, and a click on it opens a small floating card with minus, plus and reset buttons that stays open for repeated clicks. The zoom level is remembered.
- **Themes**: System, Light or Dark, switched live; Mica backdrop and Fluent controls.
- **Fonts**: choose the body font, the code font and the font size (10 to 32).
- **Toolbar**: outline, edit and save (edit comes before find), find and the theme switch stay on the bar. Open file, recent files, reload, print, show in folder, settings and About are in the menu at its right end, each with its shortcut; About sits last, behind a separator. Back and forward have no buttons; Alt+Left and Alt+Right still go through the history.
- **Recent files** can be turned off in Settings, which stops remembering opened files and hides the list, and cleared there with one button.
- **About** (last entry of the menu) opens a window of its own with the name, version and copyright of the app, its MIT license, and the license text of every piece of open-source software it ships. Each license is a card that opens to its full text and a link to the project's page; the texts are embedded in the program and only read when the window opens.
- **Drag and drop**: drop a file anywhere on the window, the page included, to open it. When several are dropped, every one that is a file (not a folder) opens; dropping only folders shows a message.
- **Print** (Ctrl+P) first renders every diagram, formula and code block that was never scrolled into view, waiting up to 5 seconds, then opens the print preview. A document shown in the dark theme prints with the light palette; Mermaid diagrams drawn for the dark theme are inverted on paper. Very large (windowed) files print the entire document, not just the part the page holds: after a confirmation, a separate print window loads the whole file with a progress bar and then opens the print preview inside it. That window waits up to 5 minutes for the page to render its diagrams, formulas and code, opens the preview as soon as the page confirms, and says that some content may be incomplete if the time runs out.
- **Fully offline**: the viewer makes no network connection of its own and sends no telemetry. A document's pictures, video and styles load only from this computer, so a remote image, a tracking pixel or an embedded YouTube or Vimeo player is blocked and shows nothing, and a link to a video site stays a plain link. The embedded browser starts with its update checks, sync, phishing and SmartScreen look-ups, usage pings and Microsoft crash reporting switched off, and the page's content security policy lets nothing but this app and the local drives load. The only time the app hands anything to the network is when you click an `http`, `https` or `mailto` link, which opens your default browser or mail program.
- **Relative links and images** inside a document work; `.md` links open in the viewer, `http`, `https` and `mailto` links open in the default handler, and nothing else is ever executed. A link to a network path (`\\server\share\...` or `file://server/...`) only opens when the current document is on that same share; otherwise it is refused without contacting the server.
- **Windows and tabs**: the **Open files in** setting sends each file you open (from Explorer or the command line, Ctrl+O, recent files or a drop) to a new window, the default, or to a new tab of the window you are working in; an empty tab is reused, and a file that is already open anywhere just has its tab brought to the front. Each tab keeps its own document, history, outline, find box and file watching; the tab strip shows in tab mode or once a window holds two tabs, middle-click closes a tab, and closing the last tab closes its window. One instance runs per signed-in Windows session and exits when its last window closes; a file passed on the command line that does not exist opens with an error bar instead of being ignored.
- **Edit side by side**: the pencil button on the toolbar (or Ctrl+E) opens an editor on the left with the render view on the right, and the outline, when shown, stays leftmost. Drag the divider to resize; neither side gets narrower than a minimum, and the split is remembered for the tab. The preview follows what you type once you pause (a short moment for a small file, up to a second and a half for a very big one), swaps in only what changed (the sections of the page that differ and, inside a section, the blocks that differ, from the second refresh on), so diagrams, formulas and images you did not touch are not drawn again, and keeps your place. Scrolling the editor moves the preview to the same stretch between two headings, and clicking a heading in the outline moves both. The editor colours headings, lists, quotes, fenced code, inline code, emphasis, links and HTML tags, and shows line numbers (switch them off in Settings). Ctrl+S (or the save button) writes the file in one step in the encoding it was read in, with its byte order mark and line endings; if a legacy code page cannot hold what you typed the file is saved as UTF-8 instead. The tab shows `*` after its name while it has unsaved changes, and closing the tab, the window, opening another document in it or reloading asks what to do with them (a Windows sign-out or shutdown is held back while any window has unsaved changes). When the file changes on disk while you edit, the editor loads the change if you have typed nothing, and otherwise keeps your text and says so. A file of more than 10 M characters, any file that opens a window at a time, and a byte-order-marked file with bytes that do not decode (saving it would change them) opens for reading only; if another program grows an open file past the limit, the editor closes and says so. The **Open Markdown files in** setting chooses whether a file starts in the render view or in the edit view. Nothing of the editor is loaded until you first edit: it lives in its own assembly, which is created and loaded then, and its memory goes back when you close the editor.
- **Diagram and image tools**: hovering a drawn diagram (Mermaid or Graphviz) or an image of at least 96 × 64 pixels floats a small toolbar at its bottom right with zoom out, zoom in, reset (the level shows between the buttons, from 25% to 800% of the size it fits the page at) and **Save as**. Each zoom click scrolls the page by as much as the picture's bottom edge moved, so the buttons stay under the pointer and can be clicked again and again. A zoomed picture scrolls inside its own block instead of widening the page, prints at the width of the paper, and a diagram keeps its zoom when a theme switch draws it again. A diagram saves as standalone SVG or as a PNG drawn at twice its size on the page background; an image saves as it is, copied from its file or decoded from a data URL. The file is written to a temporary name first, so a failed save never leaves half a picture.
- **Recovers from a crashed page**: if the page renderer crashes, the reading view restarts, reloads the current document and shows a message; if the whole WebView2 browser process exits, the message asks you to restart cMdViewer.
- **File association** for Markdown files, registered per user (see below).

## Requirements

- Windows 10 or Windows 11 (x64).
- One of:
  - the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), or
  - a self-contained publish, which bundles the runtime.
- The [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). It ships with current Windows 11 and Microsoft Edge installs.
- To build from source: the .NET 10 SDK.

## Build, test, publish

Run these from the repository root.

```powershell
dotnet build cMdViewer.slnx -c Release
dotnet test cMdViewer.slnx -c Release
```

The tests in the `WebView` category drive the real reading page in a WebView2 that is never shown, so they need the WebView2 Runtime. Leave them out with `--filter "Category!=WebView"`. Three tests only measure and do nothing unless an environment variable names the file their report goes to: `CMDVIEWER_WINDOWED_MEASURE_OUTPUT` (page memory and frames of a 100 MB-equivalent window), `CMDVIEWER_WINDOWED_VM_MEASURE_OUTPUT` (open time, indexing, find and jump times, memory and UI latency of the real view model on a generated 100 MB file) and `CMDVIEWER_EDITOR_MEASURE_OUTPUT` (load time, memory, edit and snapshot cost of the editor on a document of the largest size it edits).

Publish with `dotnet publish`. A self-contained publish bundles the runtime; leave `--self-contained` out for a smaller build that needs the .NET 10 Desktop Runtime on the target machine. Do not publish as a single file: the `Web` folder has to sit next to `cMdViewer.exe`.

```powershell
dotnet publish src\cMdViewer\cMdViewer.csproj -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o publish
```

Add `-p:StartupTrace=true` to compile in the startup trace, which appends per-stage timings to `%LOCALAPPDATA%\cMdViewer\startup-trace.log`; builds without it contain no trace at all.

Open a file from the command line with `cMdViewer.exe path\to\file.md`.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+O | Open a file |
| F5 or Ctrl+R | Reload the current file |
| Alt+Left / Alt+Right | Back / forward in history |
| Ctrl+B | Show or hide the outline |
| Ctrl+F | Find in page; puts the cursor back in the find box when find is already open |
| Enter / Shift+Enter | Next / previous match (while finding) |
| Esc | Close find and return to the page (the toolbar Find button closes it too) |
| Ctrl+P | Print |
| Ctrl+E | Edit the document beside the render view, or close the editor |
| Ctrl+S | Save the document being edited |
| Ctrl+= / Ctrl+- / Ctrl+0 | Zoom in / zoom out / reset zoom |
| Ctrl + mouse wheel | Zoom |
| Ctrl+, | Open settings |
| Ctrl+W | Close the current tab (and the window, when it is the last one) |
| Ctrl+Tab or Ctrl+PageDown | Next tab |
| Ctrl+Shift+Tab or Ctrl+PageUp | Previous tab |

## File association

With "Register as Markdown viewer" turned on (the default), cMdViewer registers itself for `.md`, `.markdown`, `.mdown`, `.mkdn`, `.mkd`, `.mdwn`, `.mdtxt` and `.mdtext` under `HKEY_CURRENT_USER`. No administrator rights are needed, and nothing outside your user profile is touched. On each start it checks the registration and repairs it if the exe moved; re-registering from a new location replaces every key it owns, so nothing stale is left behind. Turning the setting off removes the registration, including one made by another copy of cMdViewer (for example an older install folder). Only a process named `cMdViewer.exe` changes the registration; a renamed copy or a test host reports an error in Settings instead.

Be aware of what this does and does not do. Registering makes cMdViewer appear in the **Open with** list and in **Settings > Apps > Default apps**. Windows does not let an application make itself the default for a file type, so you still have to confirm it yourself: pick cMdViewer under Default apps, or choose **Open with > Choose another app > Always**. The Settings window has a button that opens the Default apps page.

## Files and limits

- Settings: `%LOCALAPPDATA%\cMdViewer\settings.json`. A corrupt file is ignored and replaced with defaults on the next save.
- Crash log: `%LOCALAPPDATA%\cMdViewer\crash.log`. An unexpected error is logged and shown in a message with the log path; an error on the UI thread then closes the app. The log is capped at 256 K characters; when it grows past that, the oldest reports are dropped.
- WebView2 profile: `%LOCALAPPDATA%\cMdViewer\WebView2`.
- Files up to **128 MB** can be opened; larger files are refused with a message.
- A file of up to **10 M characters** (10,485,760) can be edited. The editor keeps the text once more in memory, and every edit renders it again, so a larger file opens for reading only and says so. Undo remembers the last 4,096 changes.
- The editor colours the lines on screen only and reads a line up to its first 4,096 characters; a fenced code block is followed from the nearest remembered point above the screen, so an edit never makes it read the file from the top. It does not colour a fence inside a quote or a list item.
- A file of more than **50 MB** of text (52,428,800 characters) is loaded a window at a time instead of whole: the page keeps at most 50 MB of source around the viewport (fewer for dense content, where the layout limit comes first) and everything else is a placeholder. Find, the outline and links reach the whole file once the background index is done, which takes seconds on a 100 MB file; until then the outline fills progressively and a search waits. The scrollbar of such a file is an estimate (chunk size times the height per character measured so far) and is compressed so the end stays reachable; it settles as chunks are read. A file that changes on disk reloads at the heading you were reading, and one that shrinks below the limit reloads the normal way.
- Files that are not valid UTF-8 and have no byte order mark are read as Windows-1252. UTF-8 with BOM, UTF-16 and UTF-32 are detected from the BOM.
- A file of more than 256 K characters is split into chunks that are parsed one at a time. A split only happens before a heading (or, after 2 M characters without one, after a blank line) and never inside fenced code, math, an HTML block, a `:::` container, a definition list item or the front matter.
- A raw HTML container such as `<details>` or `<div>` whose content runs past a split (a heading after about 256 K characters) is closed early by the browser at that chunk boundary; nothing is lost, but the content after the boundary shows outside the container.
- A few Markdig parsing quirks (for example a lone `-` or `1.` line, or an indented `:::` line, just before the split heading) can make a chunked file render slightly differently from a single parse; this can only happen right at a split point, so at most once per 256 K characters.
- Link reference and abbreviation definitions are collected up front and shared with every chunk, so references resolve across chunk boundaries. A footnote definition is only added to the chunks that reference it. Limits of chunked files: footnote numbers restart in every chunk and each chunk lists its own footnotes at its end; only the first line of a footnote is shared with other chunks; only the first 2,000 definitions are shared, and none at all when they add up to more than 64 K characters.

## Architecture

The solution has four projects.

- `src/cMdViewer.Core` (net10.0) has no UI dependencies. It holds the Markdig pipeline and chunked renderer, `SectionStreamer`, the windowed document index (chunk table, heading ids, searchable text, on-demand chunk rendering), the document reader, watcher and history, and the settings model, service and JSON store. Rendering starts on a worker thread as soon as a file has been read, while the page may still be loading, so the first sections are ready when the page asks for them.
- `src/cMdViewer.Editor` (net10.0-windows) is the text editor, built on AvalonEdit's rope document. It only implements the contract in `cMdViewer.Core/Editing`, and the application only names it in `MarkdownEditorFactory`, so the CLR loads the assembly and AvalonEdit the first time a tab edits. The text is built off the UI thread, the view model takes a frozen snapshot of it for every preview or save without copying it, and closing the editor disposes it.
- `src/cMdViewer` (net10.0-windows, WPF) is the application: the WPF-UI `FluentWindow` views, view models (CommunityToolkit.Mvvm), services (theme, file association, fonts, dialogs, the WebView2 surface) and the single-instance coordinator. The About window (`AboutWindow`, `AboutViewModel`, `AboutNoticeCatalog`) reads its license texts from resources embedded in the assembly: `src/cMdViewer/Notices` (a list, `AboutNotices.json`, and one text file per component), the root `LICENSE`, and the `LICENSE` files of the vendored web libraries. `AppProgram` is the entry point and hands the files to an already running instance before any WPF resource loads, `App.xaml.cs` handles startup and shutdown, `AppComposition` builds the dependency injection container, and `MainWindowManager` decides which window and tab each opened file goes to. Every window and every tab gets its own container scope, so closing one releases its view models, views and WebView2.
- `tests/cMdViewer.Tests` holds the xUnit tests.

Each tab's reading surface is its own WebView2 control showing `Web/viewer.html` from the virtual host `app.example` (all tabs share one WebView2 environment and profile, and the app starts the browser with a hidden spare view while its first window is still being built), with the scripts, styles and vendored libraries under `src/cMdViewer/Web`. The host and the page talk through WebView2 JSON messages. The host sends `appearance`, `begin` (load generation, base URL, keep-position flag, and a patch flag for live edits), `section` (generation and HTML) and `end`, plus `scrollToId`, `scrollBetween` (a heading, the next heading and how far between them) and `preparePrint`; the page answers with `ready`, `sectionAck`, `rendered`, `printReady`, `activeHeading`, `zoom` (Ctrl+wheel step), `shortcut`, `link`, `saveImage` (a diagram's SVG and PNG, or an image's address) and `error`, and reports dropped files through WebView2's additional objects. Every load carries a generation number so late replies from a cancelled load are ignored, and the host keeps at most four sections in flight, which is what lets a huge document stream without flooding the page. A very large file (see Files and limits) uses a second set of messages instead of `begin`, `section` and `end`: the host sends `beginWindowed` (the source size of every chunk, the live budget and where to open), `chunk` (rendered HTML of one chunk), `scrollToChunkHeading`, `findHighlight` and `findClear`; the page answers `chunksRequested` (visible chunks first, then neighbours), `chunksReleased`, `anchorMissing` (a link to a heading in a chunk it does not hold), `windowReady` and `chunkFindCount` (the exact matches it counted in a loaded chunk). The view model answers every request on up to two worker threads, in the order asked, and sends a short notice in place of a chunk that fails to render, so the page is never left waiting; whole-file find counts in the host's index and the page only highlights what is loaded. Every local drive is mapped to a virtual host name before the page loads, so relative images load; a network share is mapped at its root on first use (the page reloads once, and again when a document from another share opens). A reload after a change on disk puts the heading you were reading back where it was on screen. Files dropped onto the page are handed to the host the same way, and navigation away from the viewer page is blocked. Its content security policy lets pictures and media load only from the app's own host and the mapped drive hosts, and the app's assemblies and libraries reference no network library, which a test checks.

## Third-party software

| Component | Used for | License |
| --- | --- | --- |
| [Markdig](https://github.com/xoofx/markdig) | Markdown parsing and HTML rendering | BSD-2-Clause |
| [Mermaid](https://github.com/mermaid-js/mermaid) | Mermaid diagrams | MIT |
| [KaTeX](https://github.com/KaTeX/KaTeX) | Math typesetting | MIT; its fonts are SIL OFL 1.1 |
| [highlight.js](https://github.com/highlightjs/highlight.js) | Syntax highlighting | BSD-3-Clause |
| [Viz.js](https://github.com/mdaines/viz-js) | Graphviz diagrams | MIT; bundles Graphviz (EPL-1.0) and Expat (MIT) |
| [WPF-UI](https://github.com/lepoco/wpfui) | Fluent controls and theming | MIT |
| [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) | Text editor control | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM helpers | MIT |
| [Microsoft.Extensions.DependencyInjection](https://github.com/dotnet/runtime) | Dependency injection | MIT |
| [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) | Embedded web view (runtime and SDK) | Microsoft license terms |

The vendored web libraries live under `src/cMdViewer/Web/vendor`. Mermaid, KaTeX and highlight.js ship their `LICENSE` file in their folder. Viz.js ships no separate license file: its notice (copyright and the Graphviz and Expat components it contains) is the comment at the top of `vendor/viz/viz-global.js`.

The About window shows the full license text of every component in this table. A new dependency needs a row in `src/cMdViewer/Notices/AboutNotices.json` and its license text next to it (`AboutNotice<Name>.txt`, copied unchanged from the project; `AboutNoticeCatalogTests` fail when a text is missing or not listed).

## License

cMdViewer is released under the [MIT License](../LICENSE). Copyright (c) 2026 comf0rts.
