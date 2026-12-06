<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/banner-dark.png">
    <img alt="cMdViewer — A fast, lightweight Markdown viewer." src="docs/images/banner-light.png" width="100%">
  </picture>
</h1>

A fast, lightweight Markdown viewer for Windows. It opens `.md` files in a native Windows 11 style window, renders diagrams and math, and stays responsive on very large files. It is a viewer first: a file only changes when you open the editor and save.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/screenshot-dark.png">
    <img alt="cMdViewer showing a Markdown document with a diagram, a highlighted code block and a table, next to the outline." src="docs/images/screenshot-light.png" width="100%">
  </picture>
</p>

## Features

- GitHub Flavored Markdown with tables, task lists, footnotes, alert blocks and more.
- Mermaid and Graphviz diagrams, KaTeX math and syntax-highlighted code.
- Streams large files: a 100 MB document opens in about a second.
- Outline pane, find in page, tabs, and a light or dark theme.
- Side-by-side editor with live preview.
- Fully offline: no telemetry and no network connection of its own.

## Build

```
dotnet build cMdViewer.slnx -c Release
dotnet test cMdViewer.slnx -c Release
dotnet publish src\cMdViewer\cMdViewer.csproj -c Release -r win-x64 --self-contained
```

Requires Windows 10 or 11 (x64), the .NET 10 SDK to build and the WebView2 Runtime to run.

Keyboard shortcuts, file association, limits and architecture: [docs/details.md](docs/details.md).

## License

MIT, see [LICENSE](LICENSE). Third-party components are listed in [docs/details.md](docs/details.md#third-party-software).
